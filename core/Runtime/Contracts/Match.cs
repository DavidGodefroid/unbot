using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Core.Contracts
{
    // Messages de match vus par la simulation. Un type par message de proto/match.proto,
    // mêmes champs. Game.Net convertit vers et depuis Protobuf ; Game.Core ne dépend
    // d'aucune bibliothèque de sérialisation. Positions dans le repère de l'escouade.

    /// <summary>Code d'opération Nakama, identique à <c>OpCode</c> dans proto/match.proto.</summary>
    public enum MatchOpCode
    {
        Unspecified = 0,
        PlayerState = 1,
        RobotSnapshot = 2,
        RobotFireIntent = 3,
        DamageReport = 4,
        ShotClaim = 5,
        RobotDamaged = 6,
        KillConfirmed = 7,
        ScoreUpdate = 8,
        WaveState = 9,
        PlacementReport = 10,
        PickupClaim = 11,
        PickupGranted = 12,
        DownedState = 13,
        HostMigration = 14,
        ColocSample = 15,
        MatchError = 16,

        /// <summary>ADR 0008.</summary>
        ServerFrame = 17,

        /// <summary>ADR 0008.</summary>
        CompactRobotSnapshot = 18,

        /// <summary>ADR 0010.</summary>
        SquadRoster = 19,

        /// <summary>ADR 0010.</summary>
        ClientFrame = 20,
    }

    /// <summary>Message de match.</summary>
    public interface IMatchMessage
    {
        MatchOpCode OpCode { get; }
    }

    public sealed class PlayerStateMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.PlayerState;

        public uint Tick { get; set; }

        public Vector3 Position { get; set; }

        public Quaternion Rotation { get; set; } = Quaternion.Identity;

        public WeaponId Weapon { get; set; }

        public PlayerStatus Status { get; set; }

        /// <summary>Vrai si la règle de couverture protège le joueur (ADR 0008).</summary>
        public bool InCover { get; set; }

        /// <summary>Siège 1 à 4, rempli par le serveur dans <see cref="ServerFrameMessage"/> ; 0 en entrée (ADR 0008).</summary>
        public uint Seat { get; set; }

        /// <summary>Position en centimètres ; un client à jour la remplit et laisse <see cref="Position"/> à zéro (ADR 0010).</summary>
        public CompactVec3Data? PositionCm { get; set; }

        /// <summary>Lacet en centièmes de degré (ADR 0010).</summary>
        public int YawCdeg { get; set; }

        /// <summary>Tangage en centièmes de degré (ADR 0010).</summary>
        public int PitchCdeg { get; set; }
    }

    public sealed class RobotPoseData
    {
        public uint RobotId { get; set; }

        public Vector3 Position { get; set; }

        /// <summary>Rotation autour de Y, en radians.</summary>
        public float Yaw { get; set; }

        public RobotState State { get; set; }

        public string TargetUserId { get; set; } = string.Empty;

        /// <summary>De 0 à 1 pendant la visée.</summary>
        public float AimProgress { get; set; }

        /// <summary>Siège du joueur visé, 0 pour aucun (ADR 0008).</summary>
        public uint TargetSeat { get; set; }
    }

    public sealed class RobotSnapshotMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.RobotSnapshot;

        public uint Tick { get; set; }

        public IReadOnlyList<RobotPoseData> Robots { get; set; } = Array.Empty<RobotPoseData>();
    }

    public sealed class RobotFireIntentMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.RobotFireIntent;

        public uint RobotId { get; set; }

        public string TargetUserId { get; set; } = string.Empty;

        public Vector3 Muzzle { get; set; }

        public uint ShotSeq { get; set; }

        /// <summary>Siège de la cible (ADR 0010).</summary>
        public uint TargetSeat { get; set; }
    }

    public sealed class DamageReportMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.DamageReport;

        public uint RobotId { get; set; }

        public uint ShotSeq { get; set; }

        public bool Blocked { get; set; }
    }

    public sealed class ShotClaimMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.ShotClaim;

        public uint ShotSeq { get; set; }

        public WeaponId Weapon { get; set; }

        public Vector3 Origin { get; set; }

        public Vector3 Direction { get; set; }

        public uint RobotId { get; set; }

        public bool WeakPoint { get; set; }

        public float Distance { get; set; }
    }

    public sealed class RobotDamagedMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.RobotDamaged;

        public uint RobotId { get; set; }

        public int Health { get; set; }

        public string ByUserId { get; set; } = string.Empty;

        /// <summary>Siège du tireur (ADR 0010).</summary>
        public uint BySeat { get; set; }
    }

    public sealed class KillConfirmedMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.KillConfirmed;

        public uint RobotId { get; set; }

        public string ByUserId { get; set; } = string.Empty;

        public int Points { get; set; }

        public IReadOnlyList<string> AssistUserIds { get; set; } = Array.Empty<string>();

        /// <summary>Siège du tireur (ADR 0010).</summary>
        public uint BySeat { get; set; }

        /// <summary>Sièges des joueurs aidants (ADR 0010).</summary>
        public IReadOnlyList<uint> AssistSeats { get; set; } = Array.Empty<uint>();
    }

    public sealed class ScoreUpdateMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.ScoreUpdate;

        public string UserId { get; set; } = string.Empty;

        public long StreakScore { get; set; }

        public float Multiplier { get; set; }

        public int Health { get; set; }

        /// <summary>Siège du joueur (ADR 0010).</summary>
        public uint Seat { get; set; }
    }

    public sealed class RobotSpawnData
    {
        public uint RobotId { get; set; }

        public RobotType Type { get; set; }
    }

    public sealed class PickupData
    {
        public uint PickupId { get; set; }

        public PickupType Type { get; set; }

        public Vector3 Position { get; set; }

        public WeaponId Weapon { get; set; }
    }

    public sealed class WaveStateMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.WaveState;

        public MatchPhase Phase { get; set; }

        public uint Wave { get; set; }

        /// <summary>Toujours inférieure à 2^63.</summary>
        public ulong Seed { get; set; }

        public IReadOnlyList<RobotSpawnData> Spawns { get; set; } = Array.Empty<RobotSpawnData>();

        public IReadOnlyList<PickupData> Pickups { get; set; } = Array.Empty<PickupData>();

        public uint NextWaveInMs { get; set; }

        /// <summary>Niveau de menace de la composition, 1 à 5 (ADR 0014).</summary>
        public uint ThreatLevel { get; set; }
    }

    public sealed class RobotPlacementData
    {
        public uint RobotId { get; set; }

        public Vector3 Position { get; set; }
    }

    public sealed class PlacementReportMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.PlacementReport;

        public IReadOnlyList<RobotPlacementData> Robots { get; set; } = Array.Empty<RobotPlacementData>();

        public IReadOnlyList<PickupData> Pickups { get; set; } = Array.Empty<PickupData>();

        public float PlayableAreaM2 { get; set; }
    }

    public sealed class PickupClaimMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.PickupClaim;

        public uint PickupId { get; set; }
    }

    public sealed class PickupGrantedMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.PickupGranted;

        public uint PickupId { get; set; }

        public string UserId { get; set; } = string.Empty;

        /// <summary>Siège du joueur (ADR 0010).</summary>
        public uint Seat { get; set; }
    }

    public sealed class DownedStateMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.DownedState;

        public string UserId { get; set; } = string.Empty;

        public uint RemainingMs { get; set; }

        public string ReviverUserId { get; set; } = string.Empty;

        public float ReviveProgress { get; set; }

        /// <summary>Siège du joueur à terre (ADR 0010).</summary>
        public uint Seat { get; set; }

        /// <summary>Siège du releveur (ADR 0010).</summary>
        public uint ReviverSeat { get; set; }
    }

    public sealed class HostMigrationMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.HostMigration;

        public string NewHostUserId { get; set; } = string.Empty;

        public RobotSnapshotMessage? LastSnapshot { get; set; }

        /// <summary>Siège du nouvel hôte (ADR 0010).</summary>
        public uint NewHostSeat { get; set; }
    }

    public sealed class ColocSampleMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.ColocSample;

        public string FromUserId { get; set; } = string.Empty;

        public ulong ServerTimeMs { get; set; }

        public Vector3 QrPosition { get; set; }

        public Quaternion QrRotation { get; set; } = Quaternion.Identity;

        public bool Still { get; set; }

        /// <summary>Côté du QR affiché par l'hôte, en mètres (ADR 0011).</summary>
        public float QrSideM { get; set; }

        /// <summary>Instant de la capture dans l'horloge du match, en secondes, estimé par l'émetteur (ADR 0012).</summary>
        public double MatchTimeS { get; set; }
    }

    public sealed class MatchErrorMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.MatchError;

        public string Code { get; set; } = string.Empty;

        public string Detail { get; set; } = string.Empty;
    }

    /// <summary>Pose compacte d'un robot (ADR 0008) : centimètres, centièmes de degré, visée de 0 à 255.</summary>
    public sealed class CompactRobotPoseData
    {
        public uint RobotId { get; set; }

        public int XCm { get; set; }

        public int YCm { get; set; }

        public int ZCm { get; set; }

        public int YawCdeg { get; set; }

        public RobotState State { get; set; }

        /// <summary>Siège du joueur visé, 0 pour aucun.</summary>
        public uint TargetSeat { get; set; }

        /// <summary>De 0 à 255.</summary>
        public uint AimProgress { get; set; }
    }

    /// <summary>Robots changés depuis le pas précédent, ou tous si <see cref="Full"/> (ADR 0008).</summary>
    public sealed class CompactRobotSnapshotMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.CompactRobotSnapshot;

        public uint Tick { get; set; }

        public IReadOnlyList<CompactRobotPoseData> Robots { get; set; } = Array.Empty<CompactRobotPoseData>();

        public bool Full { get; set; }

        /// <summary>Robots changés, en variation depuis la dernière pose envoyée au même destinataire (ADR 0010).</summary>
        public IReadOnlyList<RobotDeltaData> Deltas { get; set; } = Array.Empty<RobotDeltaData>();
    }

    /// <summary>Trame du serveur à 10 Hz : coéquipiers et robots (ADR 0008).</summary>
    public sealed class ServerFrameMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.ServerFrame;

        public uint Tick { get; set; }

        public IReadOnlyList<PlayerStateMessage> Players { get; set; } = Array.Empty<PlayerStateMessage>();

        public CompactRobotSnapshotMessage? Robots { get; set; }

        /// <summary>Événements du pas destinés à ce client (ADR 0010).</summary>
        public IReadOnlyList<RobotFireIntentMessage> FireIntents { get; set; } = Array.Empty<RobotFireIntentMessage>();

        public IReadOnlyList<RobotDamagedMessage> RobotsDamaged { get; set; } = Array.Empty<RobotDamagedMessage>();

        public IReadOnlyList<KillConfirmedMessage> Kills { get; set; } = Array.Empty<KillConfirmedMessage>();

        public IReadOnlyList<ScoreUpdateMessage> Scores { get; set; } = Array.Empty<ScoreUpdateMessage>();

        public IReadOnlyList<DownedStateMessage> Downed { get; set; } = Array.Empty<DownedStateMessage>();

        /// <summary>Poses des coéquipiers en variation (ADR 0010).</summary>
        public IReadOnlyList<PlayerDeltaData> PlayerDeltas { get; set; } = Array.Empty<PlayerDeltaData>();
    }

    /// <summary>Position en centimètres entiers (ADR 0008, 0010).</summary>
    public sealed class CompactVec3Data
    {
        public int XCm { get; set; }

        public int YCm { get; set; }

        public int ZCm { get; set; }
    }

    /// <summary>Variation d'un robot ; un champ facultatif nul est inchangé (ADR 0010).</summary>
    public sealed class RobotDeltaData
    {
        public uint RobotId { get; set; }

        public int DxCm { get; set; }

        public int DyCm { get; set; }

        public int DzCm { get; set; }

        public int DyawCdeg { get; set; }

        public RobotState? State { get; set; }

        public uint? TargetSeat { get; set; }

        public uint? AimProgress { get; set; }
    }

    /// <summary>Variation de la pose d'un coéquipier ; un champ facultatif nul est inchangé (ADR 0010).</summary>
    public sealed class PlayerDeltaData
    {
        public uint Seat { get; set; }

        public uint Dtick { get; set; }

        public int DxCm { get; set; }

        public int DyCm { get; set; }

        public int DzCm { get; set; }

        public int DyawCdeg { get; set; }

        public int DpitchCdeg { get; set; }

        public WeaponId? Weapon { get; set; }

        public PlayerStatus? Status { get; set; }

        public bool? InCover { get; set; }
    }

    public sealed class SeatAssignmentData
    {
        public uint Seat { get; set; }

        public string UserId { get; set; } = string.Empty;

        public bool Connected { get; set; }

        /// <summary>Pseudonyme du joueur, vide s'il n'en a pas (ADR 0015).</summary>
        public string DisplayName { get; set; } = string.Empty;
    }

    /// <summary>Sièges et hôte, envoyés à chaque entrée, départ et migration (ADR 0010).</summary>
    public sealed class SquadRosterMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.SquadRoster;

        public IReadOnlyList<SeatAssignmentData> Seats { get; set; } = Array.Empty<SeatAssignmentData>();

        public uint HostSeat { get; set; }
    }

    /// <summary>Pose du client et, pour l'hôte, ses robots, en une enveloppe à 10 Hz (ADR 0010).</summary>
    public sealed class ClientFrameMessage : IMatchMessage
    {
        public MatchOpCode OpCode => MatchOpCode.ClientFrame;

        public PlayerStateMessage? State { get; set; }

        public CompactRobotSnapshotMessage? Robots { get; set; }
    }

    /// <summary>Message reçu, avec son émetteur.</summary>
    public readonly struct ReceivedMatchMessage
    {
        public ReceivedMatchMessage(string senderUserId, IMatchMessage message)
        {
            SenderUserId = senderUserId;
            Message = message;
        }

        /// <summary>Identifiant de l'émetteur, vide quand le message vient du serveur.</summary>
        public string SenderUserId { get; }

        public IMatchMessage Message { get; }
    }

    public enum MatchConnectionState
    {
        Disconnected = 0,
        Connecting = 1,
        Connected = 2,

        /// <summary>Connexion perdue, reprise en cours : la place est gardée 30 s.</summary>
        Reconnecting = 3,
    }

    /// <summary>
    /// Envoi et réception des messages d'escouade (section 5). Implémenté par <c>Game.Net</c>
    /// sur le socket de match Nakama, et par un transport en mémoire dans les tests.
    /// </summary>
    public interface IMatchTransport
    {
        MatchConnectionState State { get; }

        /// <summary>Identifiant du joueur local, vide tant que la connexion n'est pas établie.</summary>
        string LocalUserId { get; }

        /// <summary>Identifiant de l'hôte de géométrie, vide hors match.</summary>
        string HostUserId { get; }

        /// <summary>Identifiants des membres présents, joueur local compris.</summary>
        IReadOnlyCollection<string> MemberUserIds { get; }

        Task JoinAsync(string matchId, CancellationToken cancellationToken);

        Task LeaveAsync(CancellationToken cancellationToken);

        /// <summary>Met le message en file d'envoi. Sans effet hors connexion.</summary>
        void Send(IMatchMessage message);

        /// <summary>Retire le plus ancien message reçu. La simulation vide la file à chaque pas,
        /// sur son propre thread.</summary>
        bool TryReceive(out ReceivedMatchMessage received);
    }
}
