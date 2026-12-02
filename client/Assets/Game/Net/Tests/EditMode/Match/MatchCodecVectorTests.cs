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
        private static readonly RobotSnapshotMessage MigrationSnapshot = new RobotSnapshotMessage
        {
            Tick = 42,
            Robots = new[] { new RobotPoseData { RobotId = 1, Position = new Vector3(1, 0, 1), Yaw = 1.5f, State = RobotState.Firing } },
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
            [nameof(MatchVectors.RobotSnapshot)] = new RobotSnapshotMessage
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
            [nameof(MatchVectors.RobotSnapshotSeats)] = new RobotSnapshotMessage
            {
                Tick = 7, Robots = new[] { new RobotPoseData { RobotId = 1, TargetSeat = 2 }, new RobotPoseData { RobotId = 2 } },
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
            [nameof(MatchVectors.WaveStateThreat)] = new WaveStateMessage
            {
                Phase = MatchPhase.Encounter, Wave = 2, Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = RobotType.Soldier } }, ThreatLevel = 5,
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
            [nameof(MatchVectors.HostMigration)] = new HostMigrationMessage { NewHostUserId = "u-3", LastSnapshot = MigrationSnapshot },
            [nameof(MatchVectors.HostMigrationEmpty)] = new HostMigrationMessage { NewHostUserId = "u-3" },
            [nameof(MatchVectors.HostMigrationSeats)] = new HostMigrationMessage
            {
                NewHostUserId = "u-3",
                LastSnapshot = new RobotSnapshotMessage { Tick = 42, Robots = new[] { new RobotPoseData { RobotId = 1, TargetSeat = 3 }, new RobotPoseData { RobotId = 2 } } },
            },
            [nameof(MatchVectors.ColocSample)] = new ColocSampleMessage
            {
                FromUserId = "u-1", ServerTimeMs = 1764590400123UL, QrPosition = new Vector3(0.5f, 1.25f, -2f), QrRotation = Quaternion.Identity, Still = true,
            },
            [nameof(MatchVectors.SeatedPlayerState)] = new PlayerStateMessage { Tick = 5, Position = Vector3.UnitX, InCover = true, Seat = 3 },
            [nameof(MatchVectors.CompactRobotSnapshot)] = new CompactRobotSnapshotMessage
            {
                Tick = 31,
                Full = true,
                Robots = new[]
                {
                    new CompactRobotPoseData
                    {
                        RobotId = 2, XCm = -150, ZCm = 325, YawCdeg = -9000, State = RobotState.Aiming, TargetSeat = 2, AimProgress = 255,
                    },
                    new CompactRobotPoseData { RobotId = 3 },
                },
            },
            [nameof(MatchVectors.ServerFrame)] = new ServerFrameMessage
            {
                Tick = 90,
                Players = new[] { new PlayerStateMessage { Tick = 4, Position = new Vector3(0, 1.5f, 0), InCover = true, Seat = 2 } },
                Robots = new CompactRobotSnapshotMessage { Tick = 31, Robots = new[] { new CompactRobotPoseData { RobotId = 1, XCm = 1 } } },
            },
            [nameof(MatchVectors.PlayerStateCompact)] = new PlayerStateMessage
            {
                Tick = 5400, Weapon = WeaponId.AssaultRifle, InCover = true, PositionCm = new CompactVec3Data { XCm = -150, YCm = 160, ZCm = 325 },
                YawCdeg = -9000, PitchCdeg = 1250,
            },
            [nameof(MatchVectors.RobotFireIntentSeat)] = new RobotFireIntentMessage { RobotId = 7, Muzzle = Vector3.UnitY, ShotSeq = 3, TargetSeat = 2 },
            [nameof(MatchVectors.RobotDamagedSeat)] = new RobotDamagedMessage { RobotId = 5, Health = 30, BySeat = 4 },
            [nameof(MatchVectors.KillConfirmedSeats)] = new KillConfirmedMessage { RobotId = 5, Points = 150, BySeat = 1, AssistSeats = new uint[] { 2, 4 } },
            [nameof(MatchVectors.ScoreUpdateSeat)] = new ScoreUpdateMessage { StreakScore = 310, Multiplier = 1.4f, Health = 60, Seat = 3 },
            [nameof(MatchVectors.PickupGrantedSeat)] = new PickupGrantedMessage { PickupId = 2, Seat = 2 },
            [nameof(MatchVectors.DownedStateSeats)] = new DownedStateMessage { RemainingMs = 9000, ReviveProgress = 0.5f, Seat = 2, ReviverSeat = 1 },
            [nameof(MatchVectors.HostMigrationSeat)] = new HostMigrationMessage { NewHostUserId = "u-3", NewHostSeat = 3 },
            [nameof(MatchVectors.SquadRoster)] = new SquadRosterMessage
            {
                Seats = new[] { new SeatAssignmentData { Seat = 1, UserId = "u-1", Connected = true }, new SeatAssignmentData { Seat = 2, UserId = "u-2" } },
                HostSeat = 1,
            },
            [nameof(MatchVectors.SquadRosterNames)] = new SquadRosterMessage
            {
                Seats = new[] { new SeatAssignmentData { Seat = 1, UserId = "u-1", Connected = true, DisplayName = "Zoé_42" }, new SeatAssignmentData { Seat = 2, UserId = "u-2" } },
                HostSeat = 1,
            },
            [nameof(MatchVectors.CompactRobotSnapshotDeltas)] = new CompactRobotSnapshotMessage
            {
                Tick = 93,
                Deltas = new[]
                {
                    new RobotDeltaData { RobotId = 2, DxCm = -7, DzCm = 3, DyawCdeg = 150 },
                    new RobotDeltaData { RobotId = 3, State = RobotState.Arriving, TargetSeat = 0, AimProgress = 0 },
                    new RobotDeltaData { RobotId = 4, State = RobotState.Firing, TargetSeat = 3, AimProgress = 255 },
                },
            },
            [nameof(MatchVectors.ServerFrameEvents)] = new ServerFrameMessage
            {
                Tick = 91,
                Robots = new CompactRobotSnapshotMessage { Tick = 93, Deltas = new[] { new RobotDeltaData { RobotId = 2, DxCm = 1 } } },
                FireIntents = new[] { new RobotFireIntentMessage { RobotId = 2, Muzzle = Vector3.UnitY, ShotSeq = 4, TargetSeat = 1 } },
                RobotsDamaged = new[] { new RobotDamagedMessage { RobotId = 5, Health = 10, BySeat = 2 } },
                Kills = new[] { new KillConfirmedMessage { RobotId = 5, Points = 100, BySeat = 2, AssistSeats = new uint[] { 1 } } },
                Scores = new[] { new ScoreUpdateMessage { StreakScore = 100, Multiplier = 1.1f, Health = 80, Seat = 2 } },
                Downed = new[] { new DownedStateMessage { RemainingMs = 5000, Seat = 3 } },
                PlayerDeltas = new[]
                {
                    new PlayerDeltaData { Seat = 2, Dtick = 3, DxCm = 4, DyCm = -1, DzCm = 2, DyawCdeg = -350, DpitchCdeg = 20 },
                    new PlayerDeltaData { Seat = 3, Dtick = 3, Weapon = WeaponId.Pistol, Status = PlayerStatus.Downed, InCover = false },
                },
            },
            [nameof(MatchVectors.ClientFrame)] = new ClientFrameMessage
            {
                State = new PlayerStateMessage { Tick = 12, PositionCm = new CompactVec3Data { XCm = 10 }, YawCdeg = 100 },
                Robots = new CompactRobotSnapshotMessage { Tick = 12, Robots = new[] { new CompactRobotPoseData { RobotId = 1, XCm = 5 } }, Full = true },
            },
            [nameof(MatchVectors.ClientFramePoseOnly)] = new ClientFrameMessage { State = new PlayerStateMessage { Tick = 13, PositionCm = new CompactVec3Data() } },
            [nameof(MatchVectors.ColocSampleSide)] = new ColocSampleMessage
            {
                FromUserId = "u-1", ServerTimeMs = 1764590400123UL, QrPosition = new Vector3(0.5f, 0, 0), QrRotation = Quaternion.Identity, Still = true, QrSideM = 0.12f,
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

            // Tous les codes de MatchOpCode sauf Unspecified.
            Assert.AreEqual(Enum.GetValues(typeof(MatchOpCode)).Length - 1, covered.Count, "un vecteur par code d'opération");
        }

        [TestCaseSource(nameof(Names))]
        public void CSharpWritesTheSameBytesAsGo(string name)
        {
            Assert.AreEqual(HexBytes.Hex(Bytes(name)), HexBytes.Hex(MatchCodec.Encode(Expected[name])));
        }

    }
}
