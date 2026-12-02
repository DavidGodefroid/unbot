using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Aller-retour Go vers C# et C# vers Go de chaque message de l'annexe D, contre les
    /// octets produits par l'implémentation Go de Protobuf (MatchVectors.g.cs, voir gen.sh).
    /// </summary>
    public sealed class MatchCodecVectorTests
    {
        private static readonly SeatedRobotSnapshot MigrationSnapshot = new SeatedRobotSnapshot
        {
            Snapshot = new RobotSnapshotMessage
            {
                Tick = 42,
                Robots = new[] { new RobotPoseData { RobotId = 1, Position = new Vector3(1, 0, 1), Yaw = 1.5f, State = RobotState.Firing } },
            },
        };

        /// <summary>Les mêmes valeurs que le JSON de gen.sh.</summary>
        internal static readonly Dictionary<string, IMatchMessage> Expected = new Dictionary<string, IMatchMessage>
        {
            [nameof(MatchVectors.PlayerState)] = new PlayerStateMessage
            {
                Tick = 123456, Position = new Vector3(1.5f, -0.25f, 1000f), Rotation = new Quaternion(0, 0.70710677f, 0, 0.70710677f),
                Weapon = WeaponId.AssaultRifle, Status = PlayerStatus.Downed,
            },
            [nameof(MatchVectors.PlayerStateDefaults)] = new PlayerStateMessage { Rotation = default },
            [nameof(MatchVectors.RobotSnapshot)] = new SeatedRobotSnapshot
            {
                Snapshot = new RobotSnapshotMessage
                {
                    Tick = 300,
                    Robots = new[]
                    {
                        new RobotPoseData
                        {
                            RobotId = 1, Position = new Vector3(2, 0, -3), Yaw = -3.1415927f, State = RobotState.Aiming, TargetUserId = "u-1", AimProgress = 0.5f,
                        },
                        new RobotPoseData { RobotId = 2 },
                    },
                },
            },
            [nameof(MatchVectors.RobotSnapshotSeats)] = new SeatedRobotSnapshot
            {
                Snapshot = new RobotSnapshotMessage { Tick = 7, Robots = new[] { new RobotPoseData { RobotId = 1 }, new RobotPoseData { RobotId = 2 } } },
                TargetSeats = new uint[] { 2 },
            },
            [nameof(MatchVectors.RobotFireIntent)] = new RobotFireIntentMessage
            {
                RobotId = 7, TargetUserId = "joueur-é", Muzzle = new Vector3(0.125f, 1.25f, 3.5f), ShotSeq = uint.MaxValue,
            },
            [nameof(MatchVectors.DamageReport)] = new DamageReportMessage { RobotId = 3, ShotSeq = 9, Blocked = true },
            [nameof(MatchVectors.ShotClaim)] = new ShotClaimMessage
            {
                ShotSeq = 12, Weapon = WeaponId.SniperRifle, Origin = new Vector3(0, 1.5f, 0), Direction = Vector3.UnitZ, RobotId = 4, WeakPoint = true, Distance = 12.75f,
            },
            [nameof(MatchVectors.RobotDamaged)] = new RobotDamagedMessage { RobotId = 5, Health = -20, ByUserId = "u-2" },
            [nameof(MatchVectors.KillConfirmed)] = new KillConfirmedMessage { RobotId = 5, ByUserId = "u-2", Points = 150, AssistUserIds = new[] { "u-1", "u-3" } },
            [nameof(MatchVectors.ScoreUpdate)] = new ScoreUpdateMessage { UserId = "u-2", StreakScore = 9007199254740993L, Multiplier = 1.5f, Health = 75 },
            [nameof(MatchVectors.WaveState)] = new WaveStateMessage
            {
                Phase = MatchPhase.Encounter, Wave = 3, Seed = long.MaxValue, NextWaveInMs = 30000,
                Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = RobotType.Soldier }, new RobotSpawnData { RobotId = 2, Type = RobotType.Marksman } },
                Pickups = new[] { new PickupData { PickupId = 1, Type = PickupType.WeaponCrate, Position = new Vector3(1, 0, 1), Weapon = WeaponId.SniperRifle } },
            },
            [nameof(MatchVectors.PlacementReport)] = new PlacementReportMessage
            {
                Robots = new[] { new RobotPlacementData { RobotId = 1, Position = new Vector3(1, 0, 2) } },
                Pickups = new[] { new PickupData { PickupId = 2 } },
                PlayableAreaM2 = 34.5f,
            },
            [nameof(MatchVectors.PickupClaim)] = new PickupClaimMessage { PickupId = 2 },
            [nameof(MatchVectors.PickupGranted)] = new PickupGrantedMessage { PickupId = 2, UserId = "u-1" },
            [nameof(MatchVectors.DownedState)] = new DownedStateMessage { UserId = "u-1", RemainingMs = 9000, ReviverUserId = "u-3", ReviveProgress = 0.25f },
            [nameof(MatchVectors.HostMigration)] = new SeatedHostMigration { NewHostUserId = "u-3", LastSnapshot = MigrationSnapshot },
            [nameof(MatchVectors.HostMigrationEmpty)] = new SeatedHostMigration { NewHostUserId = "u-3" },
            [nameof(MatchVectors.HostMigrationSeats)] = new SeatedHostMigration
            {
                NewHostUserId = "u-3",
                LastSnapshot = new SeatedRobotSnapshot
                {
                    Snapshot = new RobotSnapshotMessage { Tick = 42, Robots = new[] { new RobotPoseData { RobotId = 1 }, new RobotPoseData { RobotId = 2 } } },
                    TargetSeats = new uint[] { 3, 0 },
                },
            },
            [nameof(MatchVectors.ColocSample)] = new ColocSampleMessage
            {
                FromUserId = "u-1", ServerTimeMs = 1764590400123UL, QrPosition = new Vector3(0.5f, 1.25f, -2f), QrRotation = Quaternion.Identity, Still = true,
            },
            [nameof(MatchVectors.SeatedPlayerState)] = new SeatedPlayerState
            {
                State = new PlayerStateMessage { Tick = 5, Position = Vector3.UnitX }, InCover = true, Seat = 3,
            },
            [nameof(MatchVectors.CompactRobotSnapshot)] = new CompactRobotSnapshotMessage
            {
                Tick = 31,
                Full = true,
                Robots = new[]
                {
                    new CompactRobotPose
                    {
                        RobotId = 2, Position = new Vector3(-1.5f, 0, 3.25f), Yaw = Compact.FromCentidegrees(-9000), State = RobotState.Aiming, TargetSeat = 2, AimProgress = 1,
                    },
                    new CompactRobotPose { RobotId = 3 },
                },
            },
            [nameof(MatchVectors.ServerFrame)] = new ServerFrameMessage
            {
                Tick = 90,
                Players = new[] { new SeatedPlayerState { State = new PlayerStateMessage { Tick = 4, Position = new Vector3(0, 1.5f, 0) }, InCover = true, Seat = 2 } },
                Robots = new CompactRobotSnapshotMessage { Tick = 31, Robots = new[] { new CompactRobotPose { RobotId = 1, Position = new Vector3(0.01f, 0, 0) } } },
            },
            [nameof(MatchVectors.MatchError)] = new MatchErrorMessage { Code = "NOT_HOST", Detail = "seul l'hôte déplace les robots" },
        };

        internal static IEnumerable<string> Names => Expected.Keys;

        internal static byte[] Bytes(string name) => HexBytes.FromHex((string)typeof(MatchVectors).GetField(name).GetValue(null));

        [Test]
        public void EveryOpCodeHasAVector()
        {
            var covered = new HashSet<MatchOpCode>();
            foreach (IMatchMessage message in Expected.Values)
            {
                covered.Add(message.OpCode);
            }

            // Les 16 codes de MatchOpCode sauf Unspecified, plus les codes 17 et 18 de l'ADR 0008.
            Assert.AreEqual(Enum.GetValues(typeof(MatchOpCode)).Length - 1 + 2, covered.Count, "un vecteur par code d'opération");
        }

        [TestCaseSource(nameof(Names))]
        public void CSharpWritesTheSameBytesAsGo(string name)
        {
            Assert.AreEqual(HexBytes.Hex(Bytes(name)), HexBytes.Hex(MatchCodec.Encode(Expected[name])));
        }

        [Test]
        public void CoreFormsWriteTheSameBytesWithoutSeats()
        {
            var snapshot = (SeatedRobotSnapshot)Expected[nameof(MatchVectors.RobotSnapshot)];
            Assert.AreEqual(HexBytes.Hex(Bytes(nameof(MatchVectors.RobotSnapshot))), HexBytes.Hex(MatchCodec.Encode(snapshot.Snapshot)));
            var migration = (SeatedHostMigration)Expected[nameof(MatchVectors.HostMigration)];
            Assert.AreEqual(HexBytes.Hex(Bytes(nameof(MatchVectors.HostMigration))), HexBytes.Hex(MatchCodec.Encode(migration.ToCore())));
        }
    }
}
