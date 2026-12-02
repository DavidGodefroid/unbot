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
            if (payload == null || payload.Length > MaxPayloadBytes || opCode <= 0 || opCode > (long)Adr0008OpCodes.CompactRobotSnapshot)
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
                Adr0008OpCodes.ServerFrame => Read(ref r, new FrameBuilder(), ReadFrame)?.Build(),
                Adr0008OpCodes.CompactRobotSnapshot => Read(ref r, new CompactBuilder(), ReadCompactSnapshot)?.Build(),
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
            _ => r.Skip(f, t),
        };

        private static bool ReadSeated(ref ProtoReader r, int f, WireType t, SeatedPlayerState m) => (f, t) switch
        {
            (6, WireType.Varint) => Bool(ref r, v => m.InCover = v),
            (7, WireType.Varint) => U32(ref r, v => m.Seat = v),
            _ => ReadPlayerState(ref r, f, t, m.State),
        };

        private static bool ReadFrame(ref ProtoReader r, int f, WireType t, FrameBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Message.Tick = v),
            (2, WireType.LengthDelimited) => Add(m.Players, ReadNested(ref r, new SeatedPlayerState { State = RawState() }, ReadSeated)),
            (3, WireType.LengthDelimited) => ReadNested(ref r, m.Robots ??= new CompactBuilder(), ReadCompactSnapshot) != null,
            _ => r.Skip(f, t),
        };

        private static bool ReadCompactSnapshot(ref ProtoReader r, int f, WireType t, CompactBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Message.Tick = v),
            (2, WireType.LengthDelimited) => Add(m.Robots, ReadNested(ref r, new CompactRobotPose(), ReadCompactPose)),
            (3, WireType.Varint) => Bool(ref r, v => m.Message.Full = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadCompactPose(ref ProtoReader r, int f, WireType t, CompactRobotPose m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.LengthDelimited) => CompactVec3(ref r, m.Position, v => m.Position = v),
            (3, WireType.Varint) => S32(ref r, v => m.Yaw = Compact.FromCentidegrees(v)),
            (4, WireType.Varint) => Enum(ref r, RobotState.Destroyed, v => m.State = v),
            (5, WireType.Varint) => U32(ref r, v => m.TargetSeat = v),
            (6, WireType.Varint) => U32(ref r, v => m.AimProgress = Math.Min(v, 255u) / 255f),
            _ => r.Skip(f, t),
        };

        private static bool ReadSnapshot(ref ProtoReader r, int f, WireType t, SnapshotBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Tick = v),
            (2, WireType.LengthDelimited) => Add(m.Robots, ReadNested(ref r, new PoseBuilder(), ReadRobotPose)),
            _ => r.Skip(f, t),
        };

        private static bool ReadRobotPose(ref ProtoReader r, int f, WireType t, PoseBuilder b)
        {
            RobotPoseData m = b.Pose;
            return (f, t) switch
            {
                (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
                (2, WireType.LengthDelimited) => Vec3(ref r, m.Position, v => m.Position = v),
                (3, WireType.Fixed32) => F32(ref r, v => m.Yaw = v),
                (4, WireType.Varint) => Enum(ref r, RobotState.Destroyed, v => m.State = v),
                (5, WireType.LengthDelimited) => Str(ref r, v => m.TargetUserId = v),
                (6, WireType.Fixed32) => F32(ref r, v => m.AimProgress = v),
                (7, WireType.Varint) => U32(ref r, v => b.Seat = v),
                _ => r.Skip(f, t),
            };
        }

        private static bool ReadFireIntent(ref ProtoReader r, int f, WireType t, RobotFireIntentMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.RobotId = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.TargetUserId = v),
            (3, WireType.LengthDelimited) => Vec3(ref r, m.Muzzle, v => m.Muzzle = v),
            (4, WireType.Varint) => U32(ref r, v => m.ShotSeq = v),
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
            _ => r.Skip(f, t),
        };

        private static bool ReadKill(ref ProtoReader r, int f, WireType t, KillBuilder m) => (f, t) switch
        {
            (1, WireType.Varint) => U32(ref r, v => m.Message.RobotId = v),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.Message.ByUserId = v),
            (3, WireType.Varint) => I32(ref r, v => m.Message.Points = v),
            (4, WireType.LengthDelimited) => Str(ref r, m.Assists.Add),
            _ => r.Skip(f, t),
        };

        private static bool ReadScore(ref ProtoReader r, int f, WireType t, ScoreUpdateMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.UserId = v),
            (2, WireType.Varint) => U64(ref r, v => m.StreakScore = unchecked((long)v)),
            (3, WireType.Fixed32) => F32(ref r, v => m.Multiplier = v),
            (4, WireType.Varint) => I32(ref r, v => m.Health = v),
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
            _ => r.Skip(f, t),
        };

        private static bool ReadDowned(ref ProtoReader r, int f, WireType t, DownedStateMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.UserId = v),
            (2, WireType.Varint) => U32(ref r, v => m.RemainingMs = v),
            (3, WireType.LengthDelimited) => Str(ref r, v => m.ReviverUserId = v),
            (4, WireType.Fixed32) => F32(ref r, v => m.ReviveProgress = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadHostMigration(ref ProtoReader r, int f, WireType t, MigrationBuilder m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.NewHostUserId = v),
            (2, WireType.LengthDelimited) => ReadNested(ref r, m.Snapshot ??= new SnapshotBuilder(), ReadSnapshot) != null,
            _ => r.Skip(f, t),
        };

        private static bool ReadColoc(ref ProtoReader r, int f, WireType t, ColocSampleMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.FromUserId = v),
            (2, WireType.Varint) => U64(ref r, v => m.ServerTimeMs = v),
            (3, WireType.LengthDelimited) => Vec3(ref r, m.QrPosition, v => m.QrPosition = v),
            (4, WireType.LengthDelimited) => Quat(ref r, m.QrRotation, v => m.QrRotation = v),
            (5, WireType.Varint) => Bool(ref r, v => m.Still = v),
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

        private static bool CompactVec3(ref ProtoReader r, Vector3 current, Action<Vector3> set)
        {
            var cm = new[] { Compact.ToCentimeters(current.X), Compact.ToCentimeters(current.Y), Compact.ToCentimeters(current.Z) };
            if (ReadNested(ref r, cm, (ref ProtoReader inner, int f, WireType t, int[] v) =>
                f >= 1 && f <= 3 && t == WireType.Varint ? S32(ref inner, x => v[f - 1] = x) : inner.Skip(f, t)) == null)
            {
                return false;
            }

            set(new Vector3(cm[0] / Compact.CentimetersPerMeter, cm[1] / Compact.CentimetersPerMeter, cm[2] / Compact.CentimetersPerMeter));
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

        private sealed class PoseBuilder
        {
            public RobotPoseData Pose { get; } = new RobotPoseData();

            public uint Seat { get; set; }
        }

        private sealed class SnapshotBuilder
        {
            public uint Tick { get; set; }

            public List<PoseBuilder> Robots { get; } = new List<PoseBuilder>();

            public SeatedRobotSnapshot Build()
            {
                var poses = new RobotPoseData[Robots.Count];
                var seats = new uint[Robots.Count];
                for (int i = 0; i < poses.Length; i++)
                {
                    poses[i] = Robots[i].Pose;
                    seats[i] = Robots[i].Seat;
                }

                return new SeatedRobotSnapshot { Snapshot = new RobotSnapshotMessage { Tick = Tick, Robots = poses }, TargetSeats = seats };
            }
        }

        private sealed class MigrationBuilder
        {
            public string NewHostUserId { get; set; } = string.Empty;

            public SnapshotBuilder Snapshot { get; set; }

            public SeatedHostMigration Build() => new SeatedHostMigration { NewHostUserId = NewHostUserId, LastSnapshot = Snapshot?.Build() };
        }

        private sealed class FrameBuilder
        {
            public ServerFrameMessage Message { get; } = new ServerFrameMessage();

            public List<SeatedPlayerState> Players { get; } = new List<SeatedPlayerState>();

            public CompactBuilder Robots { get; set; }

            public ServerFrameMessage Build()
            {
                foreach (SeatedPlayerState player in Players)
                {
                    Finish(player.State);
                }

                Message.Players = Players;
                Message.Robots = Robots?.Build();
                return Message;
            }
        }

        private sealed class CompactBuilder
        {
            public CompactRobotSnapshotMessage Message { get; } = new CompactRobotSnapshotMessage();

            public List<CompactRobotPose> Robots { get; } = new List<CompactRobotPose>();

            public CompactRobotSnapshotMessage Build()
            {
                Message.Robots = Robots;
                return Message;
            }
        }

        private sealed class KillBuilder
        {
            public KillConfirmedMessage Message { get; } = new KillConfirmedMessage();

            public List<string> Assists { get; } = new List<string>();

            public KillConfirmedMessage Build()
            {
                Message.AssistUserIds = Assists;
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
