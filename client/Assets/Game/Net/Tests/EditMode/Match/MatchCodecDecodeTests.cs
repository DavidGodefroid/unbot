using System;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Lecture des vecteurs Go de MatchVectors.g.cs (voir MatchCodecVectorTests).</summary>
    public sealed class MatchCodecDecodeTests
    {
        private static System.Collections.Generic.IEnumerable<string> Names => MatchCodecVectorTests.Names;

        private static byte[] Bytes(string name) => MatchCodecVectorTests.Bytes(name);

        private static string Hex(byte[] bytes) => HexBytes.Hex(bytes);

        [TestCaseSource(nameof(Names))]
        public void CSharpReadsWhatGoWrote(string name)
        {
            IMatchMessage expected = MatchCodecVectorTests.Expected[name];

            Assert.IsTrue(MatchCodec.TryDecode((long)expected.OpCode, Bytes(name), out IMatchMessage decoded));

            // Le codage est injectif : mêmes octets, mêmes valeurs. Exception voulue : la
            // rotation nulle devient l'identité (MissingOrZeroRotationReadsAsIdentity).
            IMatchMessage read = name == nameof(MatchVectors.PlayerStateDefaults) ? new PlayerStateMessage() : expected;
            Assert.AreEqual(read.GetType(), decoded.GetType());
            Assert.AreEqual(Hex(MatchCodec.Encode(read)), Hex(MatchCodec.Encode(decoded)));
        }

        [Test]
        public void Adr0010SeatsAndCompactPoseAreRead()
        {
            MatchCodec.TryDecode(1, Bytes(nameof(MatchVectors.PlayerStateCompact)), out IMatchMessage m);
            var state = (PlayerStateMessage)m;
            Assert.AreEqual((-150, 160, 325), (state.PositionCm.XCm, state.PositionCm.YCm, state.PositionCm.ZCm));
            Assert.AreEqual((-9000, 1250), (state.YawCdeg, state.PitchCdeg));
            Assert.AreEqual(Vector3.Zero, state.Position, "position flottante absente");

            Assert.IsTrue(MatchCodec.TryDecode(7, HexBytes.FromHex("0805" + "3002" + "3004" + "3201" + "03"), out m), "assist_seats non compact puis compact");
            CollectionAssert.AreEqual(new uint[] { 2, 4, 3 }, ((KillConfirmedMessage)m).AssistSeats);
            Assert.IsFalse(MatchCodec.TryDecode(7, HexBytes.FromHex("320280"), out _), "varint tronqué dans la forme compacte");

            MatchCodec.TryDecode(19, Bytes(nameof(MatchVectors.SquadRoster)), out m);
            var roster = (SquadRosterMessage)m;
            Assert.AreEqual(1u, roster.HostSeat);
            Assert.AreEqual(("u-2", false), (roster.Seats[1].UserId, roster.Seats[1].Connected));
            Assert.AreEqual(string.Empty, roster.Seats[0].DisplayName, "roster d'avant l'ADR 0015 : pas de pseudonyme");

            MatchCodec.TryDecode(19, Bytes(nameof(MatchVectors.SquadRosterNames)), out m);
            roster = (SquadRosterMessage)m;
            Assert.AreEqual(("Zoé_42", string.Empty), (roster.Seats[0].DisplayName, roster.Seats[1].DisplayName), "ADR 0015 : display_name, UTF-8");
        }

        [Test]
        public void DecodedValuesAreTheContractValues()
        {
            MatchCodec.TryDecode(1, Bytes(nameof(MatchVectors.PlayerState)), out IMatchMessage m);
            var state = (PlayerStateMessage)m;
            Assert.AreEqual(123456u, state.Tick);
            Assert.AreEqual(new Vector3(1.5f, -0.25f, 1000f), state.Position);
            Assert.AreEqual(WeaponId.AssaultRifle, state.Weapon);
            Assert.AreEqual(PlayerStatus.Downed, state.Status);

            MatchCodec.TryDecode(9, Bytes(nameof(MatchVectors.WaveState)), out m);
            var wave = (WaveStateMessage)m;
            Assert.AreEqual((ulong)long.MaxValue, wave.Seed);
            Assert.AreEqual(RobotType.Marksman, wave.Spawns[1].Type);
            Assert.AreEqual(WeaponId.SniperRifle, wave.Pickups[0].Weapon);
            Assert.AreEqual(0u, wave.ThreatLevel, "threat_level absent");
            MatchCodec.TryDecode(9, Bytes(nameof(MatchVectors.WaveStateThreat)), out m);
            Assert.AreEqual(5u, ((WaveStateMessage)m).ThreatLevel, "threat_level, ADR 0014");

            MatchCodec.TryDecode(14, Bytes(nameof(MatchVectors.HostMigration)), out m);
            var migration = (HostMigrationMessage)m;
            Assert.AreEqual(42u, migration.LastSnapshot.Tick);
            Assert.AreEqual(RobotState.Firing, migration.LastSnapshot.Robots[0].State);
            Assert.AreEqual("u-3", migration.NewHostUserId);

            MatchCodec.TryDecode(14, Bytes(nameof(MatchVectors.HostMigrationEmpty)), out m);
            Assert.IsNull(((HostMigrationMessage)m).LastSnapshot);

            MatchCodec.TryDecode(14, Bytes(nameof(MatchVectors.HostMigrationSeats)), out m);
            CollectionAssert.AreEqual(new uint[] { 3, 0 }, ((HostMigrationMessage)m).LastSnapshot.Robots.Select(r => r.TargetSeat), "target_seat de last_snapshot");
            MatchCodec.TryDecode(2, Bytes(nameof(MatchVectors.RobotSnapshotSeats)), out m);
            CollectionAssert.AreEqual(new uint[] { 2, 0 }, ((RobotSnapshotMessage)m).Robots.Select(r => r.TargetSeat));

            MatchCodec.TryDecode(1, Bytes(nameof(MatchVectors.SeatedPlayerState)), out m);
            Assert.IsTrue(((PlayerStateMessage)m).InCover, "in_cover lu aussi dans un PlayerState seul");
            Assert.AreEqual(3u, ((PlayerStateMessage)m).Seat);

            MatchCodec.TryDecode(6, Bytes(nameof(MatchVectors.RobotDamaged)), out m);
            Assert.AreEqual(-20, ((RobotDamagedMessage)m).Health);
            MatchCodec.TryDecode(3, Bytes(nameof(MatchVectors.RobotFireIntent)), out m);
            Assert.AreEqual("joueur-é", ((RobotFireIntentMessage)m).TargetUserId);
        }

        [Test]
        public void MissingOrZeroRotationReadsAsIdentity()
        {
            MatchCodec.TryDecode(1, Bytes(nameof(MatchVectors.PlayerStateDefaults)), out IMatchMessage m);
            Assert.AreEqual(Quaternion.Identity, ((PlayerStateMessage)m).Rotation);

            MatchCodec.TryDecode(1, Array.Empty<byte>(), out m);
            Assert.AreEqual(Quaternion.Identity, ((PlayerStateMessage)m).Rotation);
        }
    }
}
