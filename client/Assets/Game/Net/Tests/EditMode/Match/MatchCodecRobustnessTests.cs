using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Un message inconnu ou mal formé est rejeté par un faux, jamais par une exception.</summary>
    public sealed class MatchCodecRobustnessTests
    {
        [TestCase(0)]
        [TestCase(21)]
        [TestCase(-1)]
        [TestCase(long.MaxValue)]
        public void UnknownOpCodeIsRejected(long opCode)
        {
            Assert.IsFalse(MatchCodec.TryDecode(opCode, Array.Empty<byte>(), out IMatchMessage message));
            Assert.IsNull(message);
        }

        [Test]
        public void NullOrOversizedPayloadIsRejected()
        {
            Assert.IsFalse(MatchCodec.TryDecode(1, null, out _));
            Assert.IsFalse(MatchCodec.TryDecode(1, new byte[MatchCodec.MaxPayloadBytes + 1], out _));
        }

        [TestCaseSource(typeof(MatchCodecVectorTests), nameof(MatchCodecVectorTests.Names))]
        public void EveryTruncationIsRejectedOrReadWithoutThrowing(string name)
        {
            byte[] full = MatchCodecVectorTests.Bytes(name);
            long op = (long)MatchCodecVectorTests.Expected[name].OpCode;
            int rejected = 0;
            for (int length = 0; length < full.Length; length++)
            {
                var cut = new byte[length];
                Array.Copy(full, cut, length);
                if (!MatchCodec.TryDecode(op, cut, out _))
                {
                    rejected++;
                }
            }

            // Une coupure au milieu d'un champ est toujours une erreur ; entre deux champs, le
            // message reste lisible (Protobuf n'a pas de longueur totale).
            Assert.Greater(rejected, 0);
        }

        [TestCase("0a", Description = "longueur absente")]
        [TestCase("0a05752d", Description = "longueur au-delà de la fin")]
        [TestCase("08ffffffffffffffffffff01", Description = "varint de onze octets")]
        [TestCase("08ffffffffffffffffff02", Description = "dixième octet au-delà de 64 bits")]
        [TestCase("00", Description = "champ numéro 0")]
        [TestCase("0b", Description = "groupe (type 3)")]
        [TestCase("0e", Description = "type 6")]
        [TestCase("0a03c3282d", Description = "UTF-8 invalide")]
        public void MalformedBytesAreRejected(string hex)
        {
            // ScoreUpdate : le champ 1 est une chaîne (« 0a »), le champ 2 un varint.
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.ScoreUpdate, HexBytes.FromHex(hex), out _));
        }

        [TestCase("1205150000c07f", Description = "position.y NaN")]
        public void OutOfContractValuesAreRejected(string hex)
        {
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex(hex), out _));
        }

        [Test]
        public void UnknownEnumValuesAreKeptRawLikeGo()
        {
            // Une ADR future peut ajouter une valeur : le message reste lisible (buf convert rend « weapon: 7 »).
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("2007" + "2804" + "0809"), out IMatchMessage m));
            var state = (PlayerStateMessage)m;
            Assert.AreEqual((WeaponId)7, state.Weapon);
            Assert.IsFalse(Enum.IsDefined(typeof(WeaponId), state.Weapon));
            Assert.AreEqual((PlayerStatus)4, state.Status);
            Assert.AreEqual(9u, state.Tick);
            StringAssert.EndsWith("2007", HexBytes.Hex(MatchCodec.Encode(new PlayerStateMessage { Weapon = (WeaponId)7 })), "réécrit tel quel");
        }

        [Test]
        public void UnknownGroupsAreSkippedLikeGo()
        {
            // Champ 20 en groupe (début a301, fin a401) contenant un varint et un groupe 21 imbriqué, puis tick = 7.
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("a301" + "0805" + "ab01" + "ac01" + "a401" + "0807"), out IMatchMessage m));
            Assert.AreEqual(7u, ((PlayerStateMessage)m).Tick);

            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("a301" + "ac01"), out _), "fin d'un autre groupe");
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("a401"), out _), "fin sans début");
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("a301" + "0805"), out _), "groupe sans fin");
        }

        [Test]
        public void FieldNumbersAboveTwoToTheTwentyNinthAreRejectedLikeGo()
        {
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("f8ffffff0f00" + "0807"), out IMatchMessage m), "2^29 − 1 : inconnu, sauté");
            Assert.AreEqual(7u, ((PlayerStateMessage)m).Tick);
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("808080801000" + "0807"), out _), "2^29 : hors format");
        }

        [Test]
        public void RepeatedSubMessagesAreMergedLikeGo()
        {
            // Deux messages concaténés se lisent comme leur fusion (google.golang.org/protobuf, vérifié avec buf convert).
            byte[] state = Concat(
                MatchCodec.Encode(new PlayerStateMessage { Position = new Vector3(1, 0, 0), Rotation = new Quaternion(0, 0.6f, 0, 0) }),
                MatchCodec.Encode(new PlayerStateMessage { Position = new Vector3(0, 2, 0), Rotation = new Quaternion(0, 0, 0, 0.8f), Tick = 4 }));
            Assert.IsTrue(MatchCodec.TryDecode(1, state, out IMatchMessage m));
            Assert.AreEqual(new Vector3(1, 2, 0), ((PlayerStateMessage)m).Position);
            Assert.AreEqual(new Quaternion(0, 0.6f, 0, 0.8f), ((PlayerStateMessage)m).Rotation);

            CompactRobotPoseData Robot(uint id) => new CompactRobotPoseData { RobotId = id };
            byte[] frame = Concat(
                MatchCodec.Encode(new ServerFrameMessage { Robots = new CompactRobotSnapshotMessage { Tick = 3, Robots = new[] { Robot(1) } } }),
                MatchCodec.Encode(new ServerFrameMessage { Robots = new CompactRobotSnapshotMessage { Robots = new[] { Robot(2) }, Full = true } }));
            Assert.IsTrue(MatchCodec.TryDecode(17, frame, out m));
            CompactRobotSnapshotMessage robots = ((ServerFrameMessage)m).Robots;
            Assert.AreEqual(3u, robots.Tick);
            Assert.IsTrue(robots.Full);
            CollectionAssert.AreEqual(new uint[] { 1, 2 }, robots.Robots.Select(r => r.RobotId));

            RobotSnapshotMessage Last(uint id, uint seat) => new RobotSnapshotMessage
            {
                Tick = id, Robots = new[] { new RobotPoseData { RobotId = id, TargetSeat = seat } },
            };
            byte[] migration = Concat(
                MatchCodec.Encode(new HostMigrationMessage { NewHostUserId = "a", LastSnapshot = Last(1, 2) }),
                MatchCodec.Encode(new HostMigrationMessage { LastSnapshot = Last(5, 0) }));
            Assert.IsTrue(MatchCodec.TryDecode(14, migration, out m));
            var merged = (HostMigrationMessage)m;
            Assert.AreEqual("a", merged.NewHostUserId);
            Assert.AreEqual(5u, merged.LastSnapshot.Tick);
            CollectionAssert.AreEqual(new uint[] { 1, 5 }, merged.LastSnapshot.Robots.Select(r => r.RobotId));
            CollectionAssert.AreEqual(new uint[] { 2, 0 }, merged.LastSnapshot.Robots.Select(r => r.TargetSeat));
        }

        private static byte[] Concat(byte[] a, byte[] b) => a.Concat(b).ToArray();

        [Test]
        public void EmptyStringsOfARepeatedFieldAreWrittenLikeGo()
        {
            // Go (protobuf v1.36.12) : KillConfirmed{assist_user_ids: ["a", "", "b"]} = 22 01 61 22 00 22 01 62.
            byte[] bytes = MatchCodec.Encode(new KillConfirmedMessage { AssistUserIds = new[] { "a", string.Empty, "b" } });
            Assert.AreEqual("2201612200220162", HexBytes.Hex(bytes));
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.KillConfirmed, bytes, out IMatchMessage decoded));
            CollectionAssert.AreEqual(new[] { "a", string.Empty, "b" }, ((KillConfirmedMessage)decoded).AssistUserIds);
        }

        [Test]
        public void ColocSampleCarriesItsMatchTimeAsADouble()
        {
            // ADR 0012 : double match_time_s = 7, après qr_side_m (6), étiquette 0x39 et 8 octets petit-boutistes.
            byte[] bytes = MatchCodec.Encode(new ColocSampleMessage { QrSideM = 0.12f, MatchTimeS = 12.345 });
            StringAssert.EndsWith("358fc2f53d39713d0ad7a3b02840", HexBytes.Hex(bytes));
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.ColocSample, bytes, out IMatchMessage decoded));
            Assert.AreEqual(12.345, ((ColocSampleMessage)decoded).MatchTimeS);
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.ColocSample, HexBytes.FromHex("39000000000000f07f"), out _), "infini refusé");
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.ColocSample, HexBytes.FromHex("39713d0ad7"), out _), "tronqué");
        }

        [Test]
        public void InfiniteFloatsAreRejected()
        {
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.ShotClaim, HexBytes.FromHex("3d0000807f"), out _), "distance +inf");
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.RobotSnapshot, HexBytes.FromHex("1205" + "1d0000807f"), out _), "lacet +inf");
        }

        [Test]
        public void UnknownFieldsOfEveryWireTypeAreSkipped()
        {
            // Champs 20 à 23 de chaque type, puis le champ 1 : ce qu'une ADR ajoutera plus tard.
            byte[] bytes = HexBytes.FromHex("a00105" + "a9010102030405060708" + "b20102abcd" + "bd0101020304" + "0807");
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, bytes, out IMatchMessage m));
            Assert.AreEqual(7u, ((PlayerStateMessage)m).Tick);
        }

        [Test]
        public void KnownFieldWithAnotherWireTypeIsSkippedLikeGo()
        {
            // Champ 1 (tick) en fixed32 : inconnu sous ce type, donc ignoré.
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex("0d01000000"), out IMatchMessage m));
            Assert.AreEqual(0u, ((PlayerStateMessage)m).Tick);
        }

        [Test]
        public void RandomBytesNeverThrow()
        {
            var random = new Random(21);
            var accepted = new Dictionary<bool, int> { [true] = 0, [false] = 0 };
            for (int i = 0; i < 20000; i++)
            {
                var bytes = new byte[random.Next(0, 40)];
                random.NextBytes(bytes);
                long op = random.Next(-1, 18);
                bool ok = MatchCodec.TryDecode(op, bytes, out IMatchMessage m);
                accepted[ok]++;
                Assert.AreEqual(ok, m != null);
            }

            Assert.Greater(accepted[false], 0);
        }

        [Test]
        public void EncodingAForeignMessageIsAProgrammingError()
        {
            Assert.Throws<ArgumentException>(() => MatchCodec.Encode(new ForeignMessage()));
            Assert.Throws<ArgumentException>(() => MatchCodec.Encode(null));
        }

        [Test]
        public void NegativeIntegersUseTenBytesLikeGo()
        {
            byte[] bytes = MatchCodec.Encode(new RobotDamagedMessage { Health = -1 });
            Assert.AreEqual("10ffffffffffffffffff01", HexBytes.Hex(bytes));
            Assert.IsTrue(MatchCodec.TryDecode((long)MatchOpCode.RobotDamaged, bytes, out IMatchMessage m));
            Assert.AreEqual(-1, ((RobotDamagedMessage)m).Health);
        }

        private sealed class ForeignMessage : IMatchMessage
        {
            public MatchOpCode OpCode => MatchOpCode.PlayerState;
        }
    }
}
