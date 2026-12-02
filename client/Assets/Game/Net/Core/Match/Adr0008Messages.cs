using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    // Messages et champs ajoutés à proto/match.proto par l'ADR 0008, que les contrats C# de
    // Game.Core (core/Runtime/Contracts/Match.cs) ne portent pas encore : pas de code 17 ni 18
    // dans MatchOpCode, pas de in_cover ni de seat dans PlayerStateMessage, pas de target_seat
    // dans RobotPoseData (donc ni dans RobotSnapshotMessage ni dans HostMigrationMessage). Ces
    // types de Game.Net les portent en attendant ; ils disparaîtront
    // quand l'orchestrateur aura complété Match.cs (voir client/README.md).

    /// <summary>Codes d'opération de l'ADR 0008, absents de <see cref="MatchOpCode"/>.</summary>
    public static class Adr0008OpCodes
    {
        public const MatchOpCode ServerFrame = (MatchOpCode)17;
        public const MatchOpCode CompactRobotSnapshot = (MatchOpCode)18;
    }

    /// <summary>Unités des formes compactes de l'ADR 0008.</summary>
    public static class Compact
    {
        public const float CentimetersPerMeter = 100f;

        public const int CentidegreesPerHalfTurn = 18000;

        public const int AimSteps = 255;

        /// <summary>Mètres vers centimètres entiers, arrondis ; borné à ±200 km (2·10^7 cm), 0 pour un réel non fini.</summary>
        public static int ToCentimeters(float meters)
        {
            if (float.IsNaN(meters) || float.IsInfinity(meters))
            {
                return 0;
            }

            return (int)Math.Round(Math.Max(-2e7, Math.Min(2e7, meters * (double)CentimetersPerMeter)));
        }

        /// <summary>Radians vers centièmes de degré dans ]−18000, 18000].</summary>
        public static int ToCentidegrees(float yaw)
        {
            if (float.IsNaN(yaw) || float.IsInfinity(yaw))
            {
                return 0;
            }

            double c = Math.Round(yaw * CentidegreesPerHalfTurn / Math.PI) % (2 * CentidegreesPerHalfTurn);
            if (c > CentidegreesPerHalfTurn)
            {
                c -= 2 * CentidegreesPerHalfTurn;
            }
            else if (c <= -CentidegreesPerHalfTurn)
            {
                c += 2 * CentidegreesPerHalfTurn;
            }

            return (int)c;
        }

        public static float FromCentidegrees(int centidegrees) => (float)(centidegrees * Math.PI / CentidegreesPerHalfTurn);

        /// <summary>Progression 0–1 vers 0–255, bornée.</summary>
        public static uint ToAimByte(float progress) =>
            float.IsNaN(progress) ? 0u : (uint)Math.Round(Math.Max(0f, Math.Min(1f, progress)) * AimSteps);
    }

    /// <summary><c>PlayerState</c> avec les champs de l'ADR 0008 : couverture déclarée et siège.</summary>
    public sealed class SeatedPlayerState : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.PlayerState;

        public PlayerStateMessage State { get; set; } = new PlayerStateMessage();

        /// <summary>Vrai si la règle de couverture de la section 4 protège le joueur.</summary>
        public bool InCover { get; set; }

        /// <summary>Siège 1 à 4, rempli par le serveur dans <c>ServerFrame</c> ; 0 en envoi.</summary>
        public uint Seat { get; set; }
    }

    /// <summary>
    /// <c>CompactRobotPose</c>, en unités du jeu : le codec convertit en centimètres entiers,
    /// centièmes de degré et visée 0–255, donc la valeur relue est arrondie à 5 mm, 0,005° et 1/510.
    /// </summary>
    public sealed class CompactRobotPose
    {
        public uint RobotId { get; set; }

        /// <summary>Mètres, repère de l'escouade.</summary>
        public Vector3 Position { get; set; }

        /// <summary>Rotation autour de Y, en radians.</summary>
        public float Yaw { get; set; }

        public RobotState State { get; set; }

        /// <summary>Siège du joueur visé, 0 sans cible.</summary>
        public uint TargetSeat { get; set; }

        /// <summary>De 0 à 1 pendant la visée.</summary>
        public float AimProgress { get; set; }
    }

    /// <summary>
    /// Code 18 (hôte vers serveur) et partie robots d'un <c>ServerFrame</c> : les robots changés
    /// depuis le pas précédent, ou tous quand <see cref="Full"/> est vrai.
    /// </summary>
    public sealed class CompactRobotSnapshotMessage : IMatchMessage
    {
        public MatchOpCode OpCode => Adr0008OpCodes.CompactRobotSnapshot;

        public uint Tick { get; set; }

        public IReadOnlyList<CompactRobotPose> Robots { get; set; } = Array.Empty<CompactRobotPose>();

        public bool Full { get; set; }
    }

    /// <summary>Code 17 (serveur vers chaque client, 10 Hz) : coéquipiers et robots.</summary>
    public sealed class ServerFrameMessage : IMatchMessage
    {
        public MatchOpCode OpCode => Adr0008OpCodes.ServerFrame;

        public uint Tick { get; set; }

        /// <summary>Dernier <c>PlayerState</c> de chaque AUTRE membre, siège rempli.</summary>
        public IReadOnlyList<SeatedPlayerState> Players { get; set; } = Array.Empty<SeatedPlayerState>();

        /// <summary>Robots changés ou complets ; null quand la trame n'en porte pas.</summary>
        public CompactRobotSnapshotMessage Robots { get; set; }
    }

    /// <summary>
    /// <c>RobotSnapshot</c> (code 2) avec <c>RobotPose.target_seat</c> (champ 7, ADR 0008), que
    /// <see cref="RobotPoseData"/> ne porte pas. Le décodeur rend ce type pour le code 2.
    /// </summary>
    public sealed class SeatedRobotSnapshot : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.RobotSnapshot;

        public RobotSnapshotMessage Snapshot { get; set; } = new RobotSnapshotMessage();

        /// <summary><c>target_seat</c> de chaque robot, dans l'ordre de <c>Snapshot.Robots</c> ; 0 sans cible.
        /// Une liste plus courte vaut 0 pour les robots qui manquent.</summary>
        public IReadOnlyList<uint> TargetSeats { get; set; } = Array.Empty<uint>();

        public uint TargetSeatAt(int index) => index >= 0 && index < TargetSeats.Count ? TargetSeats[index] : 0;
    }

    /// <summary>
    /// <c>HostMigration</c> (code 14) dont le <c>last_snapshot</c> garde <c>target_seat</c>. Le
    /// décodeur rend ce type pour le code 14.
    /// </summary>
    public sealed class SeatedHostMigration : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.HostMigration;

        public string NewHostUserId { get; set; } = string.Empty;

        /// <summary>Dernières poses des robots ; null quand le message n'en porte pas.</summary>
        public SeatedRobotSnapshot LastSnapshot { get; set; }

        /// <summary>La forme de Game.Core, sans les sièges visés.</summary>
        public HostMigrationMessage ToCore() => new HostMigrationMessage { NewHostUserId = NewHostUserId, LastSnapshot = LastSnapshot?.Snapshot };
    }
}
