using System;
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

            // Le codage est injectif : mêmes octets, mêmes valeurs. Exceptions voulues : la
            // rotation nulle devient l'identité (MissingOrZeroRotationReadsAsIdentity) ; un
            // PlayerState seul (code 1) se lit en PlayerStateMessage de Game.Core, qui n'a pas
            // encore in_cover ni seat (ils ne sont lus que dans ServerFrame).
            IMatchMessage read = name == nameof(MatchVectors.PlayerStateDefaults) ? new PlayerStateMessage()
                : expected is SeatedPlayerState seated ? seated.State : expected;
            Assert.AreEqual(read.GetType(), decoded.GetType());
            Assert.AreEqual(Hex(MatchCodec.Encode(read)), Hex(MatchCodec.Encode(decoded)));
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

            MatchCodec.TryDecode(14, Bytes(nameof(MatchVectors.HostMigration)), out m);
            var migration = (SeatedHostMigration)m;
            Assert.AreEqual(42u, migration.LastSnapshot.Snapshot.Tick);
            Assert.AreEqual(RobotState.Firing, migration.LastSnapshot.Snapshot.Robots[0].State);
            Assert.AreEqual("u-3", migration.ToCore().NewHostUserId);

            MatchCodec.TryDecode(14, Bytes(nameof(MatchVectors.HostMigrationEmpty)), out m);
            Assert.IsNull(((SeatedHostMigration)m).LastSnapshot);
            Assert.IsNull(((SeatedHostMigration)m).ToCore().LastSnapshot);

            MatchCodec.TryDecode(14, Bytes(nameof(MatchVectors.HostMigrationSeats)), out m);
            CollectionAssert.AreEqual(new uint[] { 3, 0 }, ((SeatedHostMigration)m).LastSnapshot.TargetSeats, "target_seat de last_snapshot");
            MatchCodec.TryDecode(2, Bytes(nameof(MatchVectors.RobotSnapshotSeats)), out m);
            CollectionAssert.AreEqual(new uint[] { 2, 0 }, ((SeatedRobotSnapshot)m).TargetSeats);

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
