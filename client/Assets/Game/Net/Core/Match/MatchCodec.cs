using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Encodage et décodage des messages de proto/match.proto, à la main sur le format binaire
    /// Protobuf : le client n'a ni code C# généré ni <c>Google.Protobuf</c> (docs/versions.md,
    /// point 10). Ce type, en deux fichiers (écriture ici, lecture dans MatchCodec.Read.cs), est
    /// le SEUL à connaître les numéros de champ : quand le contrat évolue (ADR), c'est ici, et
    /// seulement ici, qu'il faut ajouter les champs.
    /// <list type="bullet">
    /// <item>Octets identiques à ceux de Go pour un même message (tests contre des vecteurs
    /// produits par <c>buf convert</c>) : champs par numéro croissant, scalaires nuls omis,
    /// messages imbriqués toujours écrits.</item>
    /// <item><see cref="TryDecode"/> ne lève jamais. Il rejette un code d'opération inconnu, une
    /// entrée tronquée, un UTF-8 invalide et un réel non fini (NaN, infini). Comme en Go : un
    /// champ inconnu est ignoré (groupes compris), un numéro de champ au-delà de 2^29 − 1 est une
    /// erreur, un sous-message répété est fusionné avec le précédent, et une valeur d'énumération
    /// hors contrat est gardée brute (un ajout futur ne fait pas rejeter tout le message ;
    /// <see cref="Enum.IsDefined(Type, object)"/> la repère).</item>
    /// <item>Une rotation absente ou nulle est lue comme l'identité (Go rendrait (0, 0, 0, 0)).</item>
    /// <item>Codes 2 et 14 : lus en <see cref="SeatedRobotSnapshot"/> et <see cref="SeatedHostMigration"/>,
    /// qui gardent <c>target_seat</c> ; les types de Game.Core s'encodent aussi.</item>
    /// </list>
    /// </summary>
    public static partial class MatchCodec
    {
        /// <summary>Taille maximale acceptée d'un message reçu : un instantané de 12 robots fait moins de 1 Kio.</summary>
        public const int MaxPayloadBytes = 16 * 1024;

        /// <summary>Encode un message. Lève <see cref="ArgumentException"/> pour un type qui n'est pas de proto/match.proto.</summary>
        public static byte[] Encode(IMatchMessage message)
        {
            var w = new ProtoWriter();
            switch (message)
            {
                case PlayerStateMessage m:
                    WritePlayerState(w, new SeatedPlayerState { State = m });
                    break;
                case SeatedPlayerState m:
                    WritePlayerState(w, m);
                    break;
                case CompactRobotSnapshotMessage m:
                    WriteCompactSnapshot(w, m);
                    break;
                case ServerFrameMessage m:
                    w.UInt(1, m.Tick);
                    foreach (SeatedPlayerState player in m.Players)
                    {
                        w.Message(2, player, WritePlayerState);
                    }

                    if (m.Robots != null)
                    {
                        w.Message(3, m.Robots, WriteCompactSnapshot);
                    }

                    break;
                case RobotSnapshotMessage m:
                    WriteSnapshot(w, new SeatedRobotSnapshot { Snapshot = m });
                    break;
                case SeatedRobotSnapshot m:
                    WriteSnapshot(w, m);
                    break;
                case RobotFireIntentMessage m:
                    w.UInt(1, m.RobotId);
                    w.String(2, m.TargetUserId);
                    w.Message(3, m.Muzzle, WriteVec3);
                    w.UInt(4, m.ShotSeq);
                    break;
                case DamageReportMessage m:
                    w.UInt(1, m.RobotId);
                    w.UInt(2, m.ShotSeq);
                    w.Bool(3, m.Blocked);
                    break;
                case ShotClaimMessage m:
                    w.UInt(1, m.ShotSeq);
                    w.UInt(2, (ulong)m.Weapon);
                    w.Message(3, m.Origin, WriteVec3);
                    w.Message(4, m.Direction, WriteVec3);
                    w.UInt(5, m.RobotId);
                    w.Bool(6, m.WeakPoint);
                    w.Float(7, m.Distance);
                    break;
                case RobotDamagedMessage m:
                    w.UInt(1, m.RobotId);
                    w.Int(2, m.Health);
                    w.String(3, m.ByUserId);
                    break;
                case KillConfirmedMessage m:
                    w.UInt(1, m.RobotId);
                    w.String(2, m.ByUserId);
                    w.Int(3, m.Points);
                    foreach (string id in m.AssistUserIds)
                    {
                        w.String(4, id);
                    }

                    break;
                case ScoreUpdateMessage m:
                    w.String(1, m.UserId);
                    w.Int(2, m.StreakScore);
                    w.Float(3, m.Multiplier);
                    w.Int(4, m.Health);
                    break;
                case WaveStateMessage m:
                    w.UInt(1, (ulong)m.Phase);
                    w.UInt(2, m.Wave);
                    w.UInt(3, m.Seed);
                    foreach (RobotSpawnData spawn in m.Spawns)
                    {
                        w.Message(4, spawn, (sw, s) =>
                        {
                            sw.UInt(1, s.RobotId);
                            sw.UInt(2, (ulong)s.Type);
                        });
                    }

                    foreach (PickupData pickup in m.Pickups)
                    {
                        w.Message(5, pickup, WritePickup);
                    }

                    w.UInt(6, m.NextWaveInMs);
                    break;
                case PlacementReportMessage m:
                    foreach (RobotPlacementData robot in m.Robots)
                    {
                        w.Message(1, robot, (rw, r) =>
                        {
                            rw.UInt(1, r.RobotId);
                            rw.Message(2, r.Position, WriteVec3);
                        });
                    }

                    foreach (PickupData pickup in m.Pickups)
                    {
                        w.Message(2, pickup, WritePickup);
                    }

                    w.Float(3, m.PlayableAreaM2);
                    break;
                case PickupClaimMessage m:
                    w.UInt(1, m.PickupId);
                    break;
                case PickupGrantedMessage m:
                    w.UInt(1, m.PickupId);
                    w.String(2, m.UserId);
                    break;
                case DownedStateMessage m:
                    w.String(1, m.UserId);
                    w.UInt(2, m.RemainingMs);
                    w.String(3, m.ReviverUserId);
                    w.Float(4, m.ReviveProgress);
                    break;
                case HostMigrationMessage m:
                    w.String(1, m.NewHostUserId);
                    if (m.LastSnapshot != null)
                    {
                        w.Message(2, new SeatedRobotSnapshot { Snapshot = m.LastSnapshot }, WriteSnapshot);
                    }

                    break;
                case SeatedHostMigration m:
                    w.String(1, m.NewHostUserId);
                    if (m.LastSnapshot != null)
                    {
                        w.Message(2, m.LastSnapshot, WriteSnapshot);
                    }

                    break;
                case ColocSampleMessage m:
                    w.String(1, m.FromUserId);
                    w.UInt(2, m.ServerTimeMs);
                    w.Message(3, m.QrPosition, WriteVec3);
                    w.Message(4, m.QrRotation, WriteQuat);
                    w.Bool(5, m.Still);
                    break;
                case MatchErrorMessage m:
                    w.String(1, m.Code);
                    w.String(2, m.Detail);
                    break;
                default:
                    throw new ArgumentException("message hors de proto/match.proto : " + (message?.GetType().Name ?? "null"), nameof(message));
            }

            return w.ToArray();
        }

        // ---- Écriture des sous-messages ----

        private static void WriteVec3(ProtoWriter w, Vector3 v)
        {
            w.Float(1, v.X);
            w.Float(2, v.Y);
            w.Float(3, v.Z);
        }

        private static void WriteQuat(ProtoWriter w, Quaternion q)
        {
            w.Float(1, q.X);
            w.Float(2, q.Y);
            w.Float(3, q.Z);
            w.Float(4, q.W);
        }

        private static void WritePlayerState(ProtoWriter w, SeatedPlayerState p)
        {
            PlayerStateMessage m = p.State ?? new PlayerStateMessage();
            w.UInt(1, m.Tick);
            w.Message(2, m.Position, WriteVec3);
            w.Message(3, m.Rotation, WriteQuat);
            w.UInt(4, (ulong)m.Weapon);
            w.UInt(5, (ulong)m.Status);
            w.Bool(6, p.InCover);
            w.UInt(7, p.Seat);
        }

        private static void WriteCompactSnapshot(ProtoWriter w, CompactRobotSnapshotMessage m)
        {
            w.UInt(1, m.Tick);
            foreach (CompactRobotPose robot in m.Robots)
            {
                w.Message(2, robot, (rw, r) =>
                {
                    rw.UInt(1, r.RobotId);
                    rw.Message(2, r.Position, (vw, v) =>
                    {
                        vw.SInt(1, Compact.ToCentimeters(v.X));
                        vw.SInt(2, Compact.ToCentimeters(v.Y));
                        vw.SInt(3, Compact.ToCentimeters(v.Z));
                    });
                    rw.SInt(3, Compact.ToCentidegrees(r.Yaw));
                    rw.UInt(4, (ulong)r.State);
                    rw.UInt(5, r.TargetSeat);
                    rw.UInt(6, Compact.ToAimByte(r.AimProgress));
                });
            }

            w.Bool(3, m.Full);
        }

        private static void WritePickup(ProtoWriter w, PickupData p)
        {
            w.UInt(1, p.PickupId);
            w.UInt(2, (ulong)p.Type);
            w.Message(3, p.Position, WriteVec3);
            w.UInt(4, (ulong)p.Weapon);
        }

        private static void WriteSnapshot(ProtoWriter w, SeatedRobotSnapshot m)
        {
            RobotSnapshotMessage snapshot = m.Snapshot ?? new RobotSnapshotMessage();
            w.UInt(1, snapshot.Tick);
            for (int i = 0; i < snapshot.Robots.Count; i++)
            {
                w.Message(2, (Pose: snapshot.Robots[i], Seat: m.TargetSeatAt(i)), (rw, r) =>
                {
                    rw.UInt(1, r.Pose.RobotId);
                    rw.Message(2, r.Pose.Position, WriteVec3);
                    rw.Float(3, r.Pose.Yaw);
                    rw.UInt(4, (ulong)r.Pose.State);
                    rw.String(5, r.Pose.TargetUserId);
                    rw.Float(6, r.Pose.AimProgress);
                    rw.UInt(7, r.Seat);
                });
            }
        }
    }
}
