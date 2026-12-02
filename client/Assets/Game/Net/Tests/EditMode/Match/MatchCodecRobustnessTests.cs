using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Un message inconnu ou mal formé est rejeté par un faux, jamais par une exception.</summary>
    public sealed class MatchCodecRobustnessTests
    {
        [TestCase(0)]
        [TestCase(19)]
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

        [TestCase("2007", Description = "WeaponId hors contrat")]
        [TestCase("2804", Description = "PlayerStatus hors contrat")]
        [TestCase("1205150000c07f", Description = "position.y NaN")]
        public void OutOfContractValuesAreRejected(string hex)
        {
            Assert.IsFalse(MatchCodec.TryDecode((long)MatchOpCode.PlayerState, HexBytes.FromHex(hex), out _));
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
