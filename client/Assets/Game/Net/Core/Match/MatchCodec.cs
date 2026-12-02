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
                    WritePlayerState(w, m);
                    break;
                case CompactRobotSnapshotMessage m:
                    WriteCompactSnapshot(w, m);
                    break;
                case ServerFrameMessage m:
                    WriteServerFrame(w, m);
                    break;
                case ClientFrameMessage m:
                    if (m.State != null)
                    {
                        w.Message(1, m.State, WritePlayerState);
                    }

                    if (m.Robots != null)
                    {
                        w.Message(2, m.Robots, WriteCompactSnapshot);
                    }

                    break;
                case RobotSnapshotMessage m:
                    WriteSnapshot(w, m);
                    break;
                case RobotFireIntentMessage m:
                    WriteFireIntent(w, m);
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
                    WriteRobotDamaged(w, m);
                    break;
                case KillConfirmedMessage m:
                    WriteKill(w, m);
                    break;
                case ScoreUpdateMessage m:
                    WriteScore(w, m);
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
                    w.UInt(7, m.ThreatLevel); // ADR 0014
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
                    w.UInt(3, m.Seat);
                    break;
                case DownedStateMessage m:
                    WriteDowned(w, m);
                    break;
                case HostMigrationMessage m:
                    w.String(1, m.NewHostUserId);
                    if (m.LastSnapshot != null)
                    {
                        w.Message(2, m.LastSnapshot, WriteSnapshot);
                    }

                    w.UInt(3, m.NewHostSeat);
                    break;
                case ColocSampleMessage m:
                    w.String(1, m.FromUserId);
                    w.UInt(2, m.ServerTimeMs);
                    w.Message(3, m.QrPosition, WriteVec3);
                    w.Message(4, m.QrRotation, WriteQuat);
                    w.Bool(5, m.Still);
                    w.Float(6, m.QrSideM);
                    w.Double(7, m.MatchTimeS);
                    break;
                case MatchErrorMessage m:
                    w.String(1, m.Code);
                    w.String(2, m.Detail);
                    break;
                case SquadRosterMessage m:
                    foreach (SeatAssignmentData seat in m.Seats)
                    {
                        w.Message(1, seat, (sw, a) =>
                        {
                            sw.UInt(1, a.Seat);
                            sw.String(2, a.UserId);
                            sw.Bool(3, a.Connected);
                            sw.String(4, a.DisplayName);
                        });
                    }

                    w.UInt(2, m.HostSeat);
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

        /// <summary>Forme compacte (ADR 0010) quand <c>PositionCm</c> est rempli : <c>position</c> et
        /// <c>rotation</c> sont alors absentes, comme des messages nuls en Go.</summary>
        private static void WritePlayerState(ProtoWriter w, PlayerStateMessage m)
        {
            w.UInt(1, m.Tick);
            if (m.PositionCm == null)
            {
                w.Message(2, m.Position, WriteVec3);
                w.Message(3, m.Rotation, WriteQuat);
            }

            w.UInt(4, (ulong)m.Weapon);
            w.UInt(5, (ulong)m.Status);
            w.Bool(6, m.InCover);
            w.UInt(7, m.Seat);
            if (m.PositionCm != null)
            {
                w.Message(8, m.PositionCm, WriteCompactVec3);
            }

            w.SInt(9, m.YawCdeg);
            w.SInt(10, m.PitchCdeg);
        }

        private static void WriteCompactVec3(ProtoWriter w, CompactVec3Data v)
        {
            w.SInt(1, v.XCm);
            w.SInt(2, v.YCm);
            w.SInt(3, v.ZCm);
        }

        private static void WriteFireIntent(ProtoWriter w, RobotFireIntentMessage m)
        {
            w.UInt(1, m.RobotId);
            w.String(2, m.TargetUserId);
            w.Message(3, m.Muzzle, WriteVec3);
            w.UInt(4, m.ShotSeq);
            w.UInt(5, m.TargetSeat);
        }

        private static void WriteRobotDamaged(ProtoWriter w, RobotDamagedMessage m)
        {
            w.UInt(1, m.RobotId);
            w.Int(2, m.Health);
            w.String(3, m.ByUserId);
            w.UInt(4, m.BySeat);
        }

        private static void WriteKill(ProtoWriter w, KillConfirmedMessage m)
        {
            w.UInt(1, m.RobotId);
            w.String(2, m.ByUserId);
            w.Int(3, m.Points);
            foreach (string id in m.AssistUserIds)
            {
                w.StringElement(4, id);
            }

            w.UInt(5, m.BySeat);
            w.PackedUInts(6, m.AssistSeats);
        }

        private static void WriteScore(ProtoWriter w, ScoreUpdateMessage m)
        {
            w.String(1, m.UserId);
            w.Int(2, m.StreakScore);
            w.Float(3, m.Multiplier);
            w.Int(4, m.Health);
            w.UInt(5, m.Seat);
        }

        private static void WriteDowned(ProtoWriter w, DownedStateMessage m)
        {
            w.String(1, m.UserId);
            w.UInt(2, m.RemainingMs);
            w.String(3, m.ReviverUserId);
            w.Float(4, m.ReviveProgress);
            w.UInt(5, m.Seat);
            w.UInt(6, m.ReviverSeat);
        }

        private static void WriteCompactSnapshot(ProtoWriter w, CompactRobotSnapshotMessage m)
        {
            w.UInt(1, m.Tick);
            foreach (CompactRobotPoseData robot in m.Robots)
            {
                w.Message(2, robot, (rw, r) =>
                {
                    rw.UInt(1, r.RobotId);
                    rw.Message(2, r, (vw, v) =>
                    {
                        vw.SInt(1, v.XCm);
                        vw.SInt(2, v.YCm);
                        vw.SInt(3, v.ZCm);
                    });
                    rw.SInt(3, r.YawCdeg);
                    rw.UInt(4, (ulong)r.State);
                    rw.UInt(5, r.TargetSeat);
                    rw.UInt(6, r.AimProgress);
                });
            }

            w.Bool(3, m.Full);
            foreach (RobotDeltaData d in m.Deltas)
            {
                w.Message(4, d, WriteRobotDelta);
            }
        }

        /// <summary>Un champ <c>optional</c> non nul part même à zéro : absent = inchangé.</summary>
        private static void WriteRobotDelta(ProtoWriter w, RobotDeltaData d)
        {
            w.UInt(1, d.RobotId);
            w.SInt(2, d.DxCm);
            w.SInt(3, d.DyCm);
            w.SInt(4, d.DzCm);
            w.SInt(5, d.DyawCdeg);
            Optional(w, 6, (ulong?)d.State);
            Optional(w, 7, d.TargetSeat);
            Optional(w, 8, d.AimProgress);
        }

        private static void WritePlayerDelta(ProtoWriter w, PlayerDeltaData d)
        {
            w.UInt(1, d.Seat);
            w.UInt(2, d.Dtick);
            w.SInt(3, d.DxCm);
            w.SInt(4, d.DyCm);
            w.SInt(5, d.DzCm);
            w.SInt(6, d.DyawCdeg);
            w.SInt(7, d.DpitchCdeg);
            Optional(w, 8, (ulong?)d.Weapon);
            Optional(w, 9, (ulong?)d.Status);
            Optional(w, 10, d.InCover.HasValue ? (d.InCover.Value ? 1UL : 0UL) : (ulong?)null);
        }

        private static void Optional(ProtoWriter w, int field, ulong? value)
        {
            if (value.HasValue)
            {
                w.Present(field, value.Value);
            }
        }

        private static void WriteServerFrame(ProtoWriter w, ServerFrameMessage m)
        {
            w.UInt(1, m.Tick);
            foreach (PlayerStateMessage player in m.Players)
            {
                w.Message(2, player, WritePlayerState);
            }

            if (m.Robots != null)
            {
                w.Message(3, m.Robots, WriteCompactSnapshot);
            }

            Repeated(w, 4, m.FireIntents, WriteFireIntent);
            Repeated(w, 5, m.RobotsDamaged, WriteRobotDamaged);
            Repeated(w, 6, m.Kills, WriteKill);
            Repeated(w, 7, m.Scores, WriteScore);
            Repeated(w, 8, m.Downed, WriteDowned);
            Repeated(w, 9, m.PlayerDeltas, WritePlayerDelta);
        }

        private static void Repeated<T>(ProtoWriter w, int field, IReadOnlyList<T> items, Action<ProtoWriter, T> write)
        {
            foreach (T item in items)
            {
                w.Message(field, item, write);
            }
        }

        private static void WritePickup(ProtoWriter w, PickupData p)
        {
            w.UInt(1, p.PickupId);
            w.UInt(2, (ulong)p.Type);
            w.Message(3, p.Position, WriteVec3);
            w.UInt(4, (ulong)p.Weapon);
        }

        private static void WriteSnapshot(ProtoWriter w, RobotSnapshotMessage m)
        {
            w.UInt(1, m.Tick);
            foreach (RobotPoseData robot in m.Robots)
            {
                w.Message(2, robot, (rw, r) =>
                {
                    rw.UInt(1, r.RobotId);
                    rw.Message(2, r.Position, WriteVec3);
                    rw.Float(3, r.Yaw);
                    rw.UInt(4, (ulong)r.State);
                    rw.String(5, r.TargetUserId);
                    rw.Float(6, r.AimProgress);
                    rw.UInt(7, r.TargetSeat);
                });
            }
        }
    }
}
