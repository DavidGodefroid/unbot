using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>Lecture des messages de proto/match.proto : voir <see cref="MatchCodec"/>.</summary>
    public static partial class MatchCodec
    {
        private delegate bool FieldReader<in T>(ref ProtoReader reader, int field, WireType type, T target);

        /// <summary>Décode un message reçu. Faux, sans lever, si le code ou le contenu est hors contrat.</summary>
        public static bool TryDecode(long opCode, byte[] payload, out IMatchMessage message)
        {
            message = null;
            if (payload == null || payload.Length > MaxPayloadBytes || opCode <= 0 || opCode > (long)MatchOpCode.ClientFrame)
            {
                return false;
            }

            var r = new ProtoReader(payload, 0, payload.Length);
            IMatchMessage decoded = (MatchOpCode)opCode switch
            {
                MatchOpCode.PlayerState => Finish(Read(ref r, RawState(), ReadPlayerState)),
                MatchOpCode.RobotSnapshot => Read(ref r, new SnapshotBuilder(), ReadSnapshot)?.Build(),
                MatchOpCode.RobotFireIntent => Read(ref r, new RobotFireIntentMessage(), ReadFireIntent),
                MatchOpCode.DamageReport => Read(ref r, new DamageReportMessage(), ReadDamageReport),
                MatchOpCode.ShotClaim => Read(ref r, new ShotClaimMessage(), ReadShotClaim),
                MatchOpCode.RobotDamaged => Read(ref r, new RobotDamagedMessage(), ReadRobotDamaged),
                MatchOpCode.KillConfirmed => Read(ref r, new KillBuilder(), ReadKill)?.Build(),
                MatchOpCode.ScoreUpdate => Read(ref r, new ScoreUpdateMessage(), ReadScore),
                MatchOpCode.WaveState => Read(ref r, new WaveBuilder(), ReadWave)?.Build(),
                MatchOpCode.PlacementReport => Read(ref r, new PlacementBuilder(), ReadPlacement)?.Build(),
                MatchOpCode.PickupClaim => Read(ref r, new PickupClaimMessage(), ReadPickupClaim),
                MatchOpCode.PickupGranted => Read(ref r, new PickupGrantedMessage(), ReadPickupGranted),
                MatchOpCode.DownedState => Read(ref r, new DownedStateMessage(), ReadDowned),
                MatchOpCode.HostMigration => Read(ref r, new MigrationBuilder(), ReadHostMigration)?.Build(),
                MatchOpCode.ColocSample => Finish(Read(ref r, new ColocSampleMessage { QrRotation = default }, ReadColoc)),
                MatchOpCode.MatchError => Read(ref r, new MatchErrorMessage(), ReadError),
                MatchOpCode.ServerFrame => Read(ref r, new FrameBuilder(), ReadFrame)?.Build(),
                MatchOpCode.CompactRobotSnapshot => Read(ref r, new CompactBuilder(), ReadCompactSnapshot)?.Build(),
                MatchOpCode.SquadRoster => Read(ref r, new RosterBuilder(), ReadRoster)?.Build(),
                MatchOpCode.ClientFrame => Read(ref r, new ClientFrameBuilder(), ReadClientFrame)?.Build(),
                _ => null,
            };
            message = decoded;
            return decoded != null;
        }

        // ---- Lecture : une fonction par message, appelée pour chaque champ ----

        private static T Read<T>(ref ProtoReader r, T target, FieldReader<T> read)
            where T : class
        {
            while (!r.AtEnd)
            {
                if (!r.NextField(out int field, out WireType type) || !read(ref r, field, type, target))
                {
                    return null;
                }
            }

            return target;
        }

        /// <summary>Lit un sous-message dans <paramref name="target"/>. Pour un champ non répété, passer
        /// la cible déjà lue : une seconde occurrence la complète, comme Go fusionne.</summary>
        private static T ReadNested<T>(ref ProtoReader r, T target, FieldReader<T> read)
            where T : class
        {
            return r.Delimited(out ProtoReader inner) ? Read(ref inner, target, read) : null;
        }

        /// <summary>Rotation brute (0, 0, 0, 0) pendant la lecture, pour fusionner comme Go ; voir <see cref="Finish(PlayerStateMessage)"/>.</summary>
        private static PlayerStateMessage RawState() => new PlayerStateMessage { Rotation = default };

        private static PlayerStateMessage Finish(PlayerStateMessage m)
        {
            if (m != null && m.Rotation == default)
            {
                m.Rotation = Quaternion.Identity;
            }

            return m;
        }

        private static ColocSampleMessage Finish(ColocSampleMessage m)
        {
            if (m != null && m.QrRotation == default)
            {
                m.QrRotation = Quaternion.Identity;
            }

            return m;
        }

        private static bool ReadPlayerState(ref ProtoReader r, int f, WireType t, PlayerStateMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Tick = v),
            (2, WireType.LengthDelimited) => Vec3(ref r, m.Position, v => m.Position = v),
            (3, WireType.LengthDelimited) => Quat(ref r, m.Rotation, v => m.Rotation = v),
            (4, WireType.Varint) => Enum(ref r, WeaponId.SniperRifle, v => m.Weapon = v),
            (5, WireType.Varint) => Enum(ref r, PlayerStatus.Paused, v => m.Status = v),
            (6, WireType.Varint) => Bool(ref r, v => m.InCover = v),
            (7, WireType.Varint) => U32(ref r, v => m.Seat = v),
            (8, WireType.LengthDelimited) => ReadNested(ref r, m.PositionCm ??= new CompactVec3Data(), ReadCompactVec3) != null,
            (9, WireType.Varint) => S32(ref r, v => m.YawCdeg = v),
            (10, WireType.Varint) => S32(ref r, v => m.PitchCdeg = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadCompactVec3(ref ProtoReader r, int f, WireType t, CompactVec3Data m) => (f, t) switch
        {
            (1, WireType.Varint) => S32(ref r, v => m.XCm = v),
            (2, WireType.Varint) => S32(ref r, v => m.YCm = v),
            (3, WireType.Varint) => S32(ref r, v => m.ZCm = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadRoster(ref ProtoReader r, int f, WireType t, RosterBuilder m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Add(m.Seats, ReadNested(ref r, new SeatAssignmentData(), ReadSeat)),
            (2, WireType.Varint) => U32(ref r, v => m.Message.HostSeat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadSeat(ref ProtoReader r, int f, WireType t, SeatAssignmentData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Seat = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.UserId = v),
            (3, WireType.Varint) => Bool(ref r, v => m.Connected = v),
            (4, WireType.LengthDelimited) => Str(ref r, v => m.DisplayName = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadFrame(ref ProtoReader r, int f, WireType t, FrameBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Message.Tick = v),
            (2, WireType.LengthDelimited) => Add(m.Players, ReadNested(ref r, RawState(), ReadPlayerState)),
            (3, WireType.LengthDelimited) => ReadNested(ref r, m.Robots ??= new CompactBuilder(), ReadCompactSnapshot) != null,
            (4, WireType.LengthDelimited) => Add(m.FireIntents, ReadNested(ref r, new RobotFireIntentMessage(), ReadFireIntent)),
            (5, WireType.LengthDelimited) => Add(m.RobotsDamaged, ReadNested(ref r, new RobotDamagedMessage(), ReadRobotDamaged)),
            (6, WireType.LengthDelimited) => Add(m.Kills, ReadNested(ref r, new KillBuilder(), ReadKill)),
            (7, WireType.LengthDelimited) => Add(m.Scores, ReadNested(ref r, new ScoreUpdateMessage(), ReadScore)),
            (8, WireType.LengthDelimited) => Add(m.Downed, ReadNested(ref r, new DownedStateMessage(), ReadDowned)),
            (9, WireType.LengthDelimited) => Add(m.PlayerDeltas, ReadNested(ref r, new PlayerDeltaData(), ReadPlayerDelta)),
            _ => r.Skip(f, t),
        };

        private static bool ReadClientFrame(ref ProtoReader r, int f, WireType t, ClientFrameBuilder m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => ReadNested(ref r, m.State ??= RawState(), ReadPlayerState) != null,
            (2, WireType.LengthDelimited) => ReadNested(ref r, m.Robots ??= new CompactBuilder(), ReadCompactSnapshot) != null,
            _ => r.Skip(f, t),
        };

        private static bool ReadRobotDelta(ref ProtoReader r, int f, WireType t, RobotDeltaData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.Varint) => S32(ref r, v => m.DxCm = v),
            (3, WireType.Varint) => S32(ref r, v => m.DyCm = v),
            (4, WireType.Varint) => S32(ref r, v => m.DzCm = v),
            (5, WireType.Varint) => S32(ref r, v => m.DyawCdeg = v),
            (6, WireType.Varint) => Enum(ref r, RobotState.Destroyed, v => m.State = v),
            (7, WireType.Varint) => U32(ref r, v => m.TargetSeat = v),
            (8, WireType.Varint) => U32(ref r, v => m.AimProgress = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadPlayerDelta(ref ProtoReader r, int f, WireType t, PlayerDeltaData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Seat = v),
            (2, WireType.Varint) => U32(ref r, v => m.Dtick = v),
            (3, WireType.Varint) => S32(ref r, v => m.DxCm = v),
            (4, WireType.Varint) => S32(ref r, v => m.DyCm = v),
            (5, WireType.Varint) => S32(ref r, v => m.DzCm = v),
            (6, WireType.Varint) => S32(ref r, v => m.DyawCdeg = v),
            (7, WireType.Varint) => S32(ref r, v => m.DpitchCdeg = v),
            (8, WireType.Varint) => Enum(ref r, WeaponId.SniperRifle, v => m.Weapon = v),
            (9, WireType.Varint) => Enum(ref r, PlayerStatus.Paused, v => m.Status = v),
            (10, WireType.Varint) => Bool(ref r, v => m.InCover = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadCompactSnapshot(ref ProtoReader r, int f, WireType t, CompactBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Message.Tick = v),
            (2, WireType.LengthDelimited) => Add(m.Robots, ReadNested(ref r, new CompactRobotPoseData(), ReadCompactPose)),
            (3, WireType.Varint) => Bool(ref r, v => m.Message.Full = v),
            (4, WireType.LengthDelimited) => Add(m.Deltas, ReadNested(ref r, new RobotDeltaData(), ReadRobotDelta)),
            _ => r.Skip(f, t),
        };

        private static bool ReadCompactPose(ref ProtoReader r, int f, WireType t, CompactRobotPoseData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.LengthDelimited) => ReadNested(ref r, m, ReadCompactPosition) != null,
            (3, WireType.Varint) => S32(ref r, v => m.YawCdeg = v),
            (4, WireType.Varint) => Enum(ref r, RobotState.Destroyed, v => m.State = v),
            (5, WireType.Varint) => U32(ref r, v => m.TargetSeat = v),
            (6, WireType.Varint) => U32(ref r, v => m.AimProgress = v),
            _ => r.Skip(f, t),
        };

        /// <summary><c>CompactVec3</c> d'une pose de robot, lu dans ses champs XCm, YCm et ZCm.</summary>
        private static bool ReadCompactPosition(ref ProtoReader r, int f, WireType t, CompactRobotPoseData m) => (f, t) switch
        {
            (1, WireType.Varint) => S32(ref r, v => m.XCm = v),
            (2, WireType.Varint) => S32(ref r, v => m.YCm = v),
            (3, WireType.Varint) => S32(ref r, v => m.ZCm = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadSnapshot(ref ProtoReader r, int f, WireType t, SnapshotBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Tick = v),
            (2, WireType.LengthDelimited) => Add(m.Robots, ReadNested(ref r, new RobotPoseData(), ReadRobotPose)),
            _ => r.Skip(f, t),
        };

        private static bool ReadRobotPose(ref ProtoReader r, int f, WireType t, RobotPoseData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.LengthDelimited) => Vec3(ref r, m.Position, v => m.Position = v),
            (3, WireType.Fixed32) => F32(ref r, v => m.Yaw = v),
            (4, WireType.Varint) => Enum(ref r, RobotState.Destroyed, v => m.State = v),
            (5, WireType.LengthDelimited) => Str(ref r, v => m.TargetUserId = v),
            (6, WireType.Fixed32) => F32(ref r, v => m.AimProgress = v),
            (7, WireType.Varint) => U32(ref r, v => m.TargetSeat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadFireIntent(ref ProtoReader r, int f, WireType t, RobotFireIntentMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.TargetUserId = v),
            (3, WireType.LengthDelimited) => Vec3(ref r, m.Muzzle, v => m.Muzzle = v),
            (4, WireType.Varint) => U32(ref r, v => m.ShotSeq = v),
            (5, WireType.Varint) => U32(ref r, v => m.TargetSeat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadDamageReport(ref ProtoReader r, int f, WireType t, DamageReportMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.Varint) => U32(ref r, v => m.ShotSeq = v),
            (3, WireType.Varint) => Bool(ref r, v => m.Blocked = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadShotClaim(ref ProtoReader r, int f, WireType t, ShotClaimMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.ShotSeq = v),
            (2, WireType.Varint) => Enum(ref r, WeaponId.SniperRifle, v => m.Weapon = v),
            (3, WireType.LengthDelimited) => Vec3(ref r, m.Origin, v => m.Origin = v),
            (4, WireType.LengthDelimited) => Vec3(ref r, m.Direction, v => m.Direction = v),
            (5, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (6, WireType.Varint) => Bool(ref r, v => m.WeakPoint = v),
            (7, WireType.Fixed32) => F32(ref r, v => m.Distance = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadRobotDamaged(ref ProtoReader r, int f, WireType t, RobotDamagedMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.Varint) => I32(ref r, v => m.Health = v),
            (3, WireType.LengthDelimited) => Str(ref r, v => m.ByUserId = v),
            (4, WireType.Varint) => U32(ref r, v => m.BySeat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadKill(ref ProtoReader r, int f, WireType t, KillBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Message.RobotId = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.Message.ByUserId = v),
            (3, WireType.Varint) => I32(ref r, v => m.Message.Points = v),
            (4, WireType.LengthDelimited) => Str(ref r, m.Assists.Add),
            (5, WireType.Varint) => U32(ref r, v => m.Message.BySeat = v),
            (6, WireType.Varint) => U32(ref r, m.AssistSeats.Add),
            (6, WireType.LengthDelimited) => PackedU32(ref r, m.AssistSeats.Add),
            _ => r.Skip(f, t),
        };

        private static bool ReadScore(ref ProtoReader r, int f, WireType t, ScoreUpdateMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.UserId = v),
            (2, WireType.Varint) => U64(ref r, v => m.StreakScore = unchecked((long)v)),
            (3, WireType.Fixed32) => F32(ref r, v => m.Multiplier = v),
            (4, WireType.Varint) => I32(ref r, v => m.Health = v),
            (5, WireType.Varint) => U32(ref r, v => m.Seat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadWave(ref ProtoReader r, int f, WireType t, WaveBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => Enum(ref r, MatchPhase.Intermission, v => m.Message.Phase = v),
            (2, WireType.Varint) => U32(ref r, v => m.Message.Wave = v),
            (3, WireType.Varint) => U64(ref r, v => m.Message.Seed = v),
            (4, WireType.LengthDelimited) => Add(m.Spawns, ReadNested(ref r, new RobotSpawnData(), ReadSpawn)),
            (5, WireType.LengthDelimited) => Add(m.Pickups, ReadNested(ref r, new PickupData(), ReadPickup)),
            (6, WireType.Varint) => U32(ref r, v => m.Message.NextWaveInMs = v),
            (7, WireType.Varint) => U32(ref r, v => m.Message.ThreatLevel = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadSpawn(ref ProtoReader r, int f, WireType t, RobotSpawnData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.Varint) => Enum(ref r, RobotType.Marksman, v => m.Type = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadPickup(ref ProtoReader r, int f, WireType t, PickupData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.PickupId = v),
            (2, WireType.Varint) => Enum(ref r, PickupType.WeaponCrate, v => m.Type = v),
            (3, WireType.LengthDelimited) => Vec3(ref r, m.Position, v => m.Position = v),
            (4, WireType.Varint) => Enum(ref r, WeaponId.SniperRifle, v => m.Weapon = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadPlacement(ref ProtoReader r, int f, WireType t, PlacementBuilder m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Add(m.Robots, ReadNested(ref r, new RobotPlacementData(), ReadRobotPlacement)),
            (2, WireType.LengthDelimited) => Add(m.Pickups, ReadNested(ref r, new PickupData(), ReadPickup)),
            (3, WireType.Fixed32) => F32(ref r, v => m.Message.PlayableAreaM2 = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadRobotPlacement(ref ProtoReader r, int f, WireType t, RobotPlacementData m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.LengthDelimited) => Vec3(ref r, m.Position, v => m.Position = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadPickupClaim(ref ProtoReader r, int f, WireType t, PickupClaimMessage m) =>
            f == 1 && t == WireType.Varint ? U32(ref r, v => m.PickupId = v) : r.Skip(f, t);

        private static bool ReadPickupGranted(ref ProtoReader r, int f, WireType t, PickupGrantedMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.PickupId = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.UserId = v),
            (3, WireType.Varint) => U32(ref r, v => m.Seat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadDowned(ref ProtoReader r, int f, WireType t, DownedStateMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.UserId = v),
            (2, WireType.Varint) => U32(ref r, v => m.RemainingMs = v),
            (3, WireType.LengthDelimited) => Str(ref r, v => m.ReviverUserId = v),
            (4, WireType.Fixed32) => F32(ref r, v => m.ReviveProgress = v),
            (5, WireType.Varint) => U32(ref r, v => m.Seat = v),
            (6, WireType.Varint) => U32(ref r, v => m.ReviverSeat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadHostMigration(ref ProtoReader r, int f, WireType t, MigrationBuilder m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.NewHostUserId = v),
            (2, WireType.LengthDelimited) => ReadNested(ref r, m.Snapshot ??= new SnapshotBuilder(), ReadSnapshot) != null,
            (3, WireType.Varint) => U32(ref r, v => m.NewHostSeat = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadColoc(ref ProtoReader r, int f, WireType t, ColocSampleMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.FromUserId = v),
            (2, WireType.Varint) => U64(ref r, v => m.ServerTimeMs = v),
            (3, WireType.LengthDelimited) => Vec3(ref r, m.QrPosition, v => m.QrPosition = v),
            (4, WireType.LengthDelimited) => Quat(ref r, m.QrRotation, v => m.QrRotation = v),
            (5, WireType.Varint) => Bool(ref r, v => m.Still = v),
            (6, WireType.Fixed32) => F32(ref r, v => m.QrSideM = v),
            (7, WireType.Fixed64) => F64(ref r, v => m.MatchTimeS = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadError(ref ProtoReader r, int f, WireType t, MatchErrorMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.Code = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.Detail = v),
            _ => r.Skip(f, t),
        };

        // ---- Scalaires ----

        private static bool U64(ref ProtoReader r, Action<ulong> set)
        {
            if (!r.Varint(out ulong v))
            {
                return false;
            }

            set(v);
            return true;
        }

        /// <summary>uint32 : les bits de poids fort sont tronqués, comme en Go.</summary>
        private static bool U32(ref ProtoReader r, Action<uint> set) => U64(ref r, v => set(unchecked((uint)v)));

        /// <summary>uint32 répétés en forme compacte : une suite de varints dans un champ délimité.</summary>
        private static bool PackedU32(ref ProtoReader r, Action<uint> add)
        {
            if (!r.Delimited(out ProtoReader inner))
            {
                return false;
            }

            while (!inner.AtEnd)
            {
                if (!U32(ref inner, add))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool I32(ref ProtoReader r, Action<int> set) => U64(ref r, v => set(unchecked((int)v)));

        /// <summary>sint32 : zigzag sur les 32 bits de poids faible, comme en Go.</summary>
        private static bool S32(ref ProtoReader r, Action<int> set) => U64(ref r, v =>
        {
            uint u = unchecked((uint)v);
            set(unchecked((int)(u >> 1) ^ -(int)(u & 1)));
        });

        private static bool Bool(ref ProtoReader r, Action<bool> set) => U64(ref r, v => set(v != 0));

        /// <summary>
        /// Énumération : une valeur au-delà de <paramref name="last"/> (ajoutée par une ADR future)
        /// est gardée brute, tronquée à 32 bits comme en Go, au lieu de faire rejeter tout le message.
        /// </summary>
        private static bool Enum<TEnum>(ref ProtoReader r, TEnum last, Action<TEnum> set)
            where TEnum : struct, System.Enum
        {
            _ = last; // dernière valeur du contrat, pour la lecture ; voir Enum.IsDefined côté appelant
            return U64(ref r, v => set((TEnum)(object)unchecked((int)v)));
        }

        /// <summary>Réel double ; non fini : message hors contrat, comme pour les réels simples.</summary>
        private static bool F64(ref ProtoReader r, Action<double> set)
        {
            if (!r.Fixed64(out ulong bits))
            {
                return false;
            }

            double v = BitConverter.Int64BitsToDouble(unchecked((long)bits));
            if (double.IsNaN(v) || double.IsInfinity(v))
            {
                return false;
            }

            set(v);
            return true;
        }

        private static bool F32(ref ProtoReader r, Action<float> set)
        {
            if (!r.Fixed32(out uint bits))
            {
                return false;
            }

            float v = BitConverter.Int32BitsToSingle(unchecked((int)bits));
            if (float.IsNaN(v) || float.IsInfinity(v))
            {
                return false;
            }

            set(v);
            return true;
        }

        private static bool Str(ref ProtoReader r, Action<string> set)
        {
            if (!r.String(out string v))
            {
                return false;
            }

            set(v);
            return true;
        }

        private static bool Vec3(ref ProtoReader r, Vector3 current, Action<Vector3> set)
        {
            var v = new[] { current.X, current.Y, current.Z };
            if (ReadNested(ref r, v, ReadFloats) == null)
            {
                return false;
            }

            set(new Vector3(v[0], v[1], v[2]));
            return true;
        }

        /// <summary>Rotation brute : la rotation nulle devient l'identité à la fin du message (Finish).</summary>
        private static bool Quat(ref ProtoReader r, Quaternion current, Action<Quaternion> set)
        {
            var v = new[] { current.X, current.Y, current.Z, current.W };
            if (ReadNested(ref r, v, ReadFloats) == null)
            {
                return false;
            }

            set(new Quaternion(v[0], v[1], v[2], v[3]));
            return true;
        }

        /// <summary>Vec3 (champs 1 à 3) et Quat (champs 1 à 4) : des réels fixed32.</summary>
        private static bool ReadFloats(ref ProtoReader r, int f, WireType t, float[] v)
        {
            return f >= 1 && f <= v.Length && t == WireType.Fixed32 ? F32(ref r, x => v[f - 1] = x) : r.Skip(f, t);
        }

        private static bool Add<T>(List<T> list, T item)
            where T : class
        {
            if (item == null)
            {
                return false;
            }

            list.Add(item);
            return true;
        }

        // ---- Messages à champs répétés : les listes du contrat sont en lecture seule ----

        private sealed class SnapshotBuilder
        {
            public uint Tick { get; set; }

            public List<RobotPoseData> Robots { get; } = new List<RobotPoseData>();

            public RobotSnapshotMessage Build() => new RobotSnapshotMessage { Tick = Tick, Robots = Robots };
        }

        private sealed class MigrationBuilder
        {
            public string NewHostUserId { get; set; } = string.Empty;

            public SnapshotBuilder Snapshot { get; set; }

            public uint NewHostSeat { get; set; }

            public HostMigrationMessage Build() =>
                new HostMigrationMessage { NewHostUserId = NewHostUserId, LastSnapshot = Snapshot?.Build(), NewHostSeat = NewHostSeat };
        }

        private sealed class FrameBuilder
        {
            public ServerFrameMessage Message { get; } = new ServerFrameMessage();

            public List<PlayerStateMessage> Players { get; } = new List<PlayerStateMessage>();

            public CompactBuilder Robots { get; set; }

            public List<RobotFireIntentMessage> FireIntents { get; } = new List<RobotFireIntentMessage>();

            public List<RobotDamagedMessage> RobotsDamaged { get; } = new List<RobotDamagedMessage>();

            public List<KillBuilder> Kills { get; } = new List<KillBuilder>();

            public List<ScoreUpdateMessage> Scores { get; } = new List<ScoreUpdateMessage>();

            public List<DownedStateMessage> Downed { get; } = new List<DownedStateMessage>();

            public List<PlayerDeltaData> PlayerDeltas { get; } = new List<PlayerDeltaData>();

            public ServerFrameMessage Build()
            {
                foreach (PlayerStateMessage player in Players)
                {
                    Finish(player);
                }

                Message.Players = Players;
                Message.Robots = Robots?.Build();
                Message.FireIntents = FireIntents;
                Message.RobotsDamaged = RobotsDamaged;
                Message.Kills = Kills.ConvertAll(k => k.Build());
                Message.Scores = Scores;
                Message.Downed = Downed;
                Message.PlayerDeltas = PlayerDeltas;
                return Message;
            }
        }

        private sealed class ClientFrameBuilder
        {
            public PlayerStateMessage State { get; set; }

            public CompactBuilder Robots { get; set; }

            public ClientFrameMessage Build() => new ClientFrameMessage { State = Finish(State), Robots = Robots?.Build() };
        }

        private sealed class CompactBuilder
        {
            public CompactRobotSnapshotMessage Message { get; } = new CompactRobotSnapshotMessage();

            public List<CompactRobotPoseData> Robots { get; } = new List<CompactRobotPoseData>();

            public List<RobotDeltaData> Deltas { get; } = new List<RobotDeltaData>();

            public CompactRobotSnapshotMessage Build()
            {
                Message.Robots = Robots;
                Message.Deltas = Deltas;
                return Message;
            }
        }

        private sealed class KillBuilder
        {
            public KillConfirmedMessage Message { get; } = new KillConfirmedMessage();

            public List<string> Assists { get; } = new List<string>();

            public List<uint> AssistSeats { get; } = new List<uint>();

            public KillConfirmedMessage Build()
            {
                Message.AssistUserIds = Assists;
                Message.AssistSeats = AssistSeats;
                return Message;
            }
        }

        private sealed class RosterBuilder
        {
            public SquadRosterMessage Message { get; } = new SquadRosterMessage();

            public List<SeatAssignmentData> Seats { get; } = new List<SeatAssignmentData>();

            public SquadRosterMessage Build()
            {
                Message.Seats = Seats;
                return Message;
            }
        }

        private sealed class WaveBuilder
        {
            public WaveStateMessage Message { get; } = new WaveStateMessage();

            public List<RobotSpawnData> Spawns { get; } = new List<RobotSpawnData>();

            public List<PickupData> Pickups { get; } = new List<PickupData>();

            public WaveStateMessage Build()
            {
                Message.Spawns = Spawns;
                Message.Pickups = Pickups;
                return Message;
            }
        }

        private sealed class PlacementBuilder
        {
            public PlacementReportMessage Message { get; } = new PlacementReportMessage();

            public List<RobotPlacementData> Robots { get; } = new List<RobotPlacementData>();

            public List<PickupData> Pickups { get; } = new List<PickupData>();

            public PlacementReportMessage Build()
            {
                Message.Robots = Robots;
                Message.Pickups = Pickups;
                return Message;
            }
        }
    }
}
