using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Core.Contracts
{
    // Types des RPC de docs/rpc.md, vus par la simulation. Game.Net fait la conversion JSON.

    /// <summary>Codes d'erreur des RPC (annexe D), plus <see cref="Offline"/> côté client.</summary>
    public enum BackendErrorCode
    {
        None = 0,
        Unauthenticated,
        InvalidArgument,
        NotFound,
        AlreadyCompleted,
        Expired,
        RateLimited,
        Implausible,
        VersionMismatch,
        SquadFull,

        /// <summary>Le serveur est injoignable : le jeu continue hors connexion.</summary>
        Offline,

        /// <summary>Erreur non prévue par le contrat.</summary>
        Unknown,
    }

    /// <summary>Résultat d'un appel au backend : une valeur ou une erreur, jamais d'exception
    /// pour une erreur prévue par le contrat.</summary>
    public readonly struct BackendResult<T>
        where T : class
    {
        private BackendResult(T? value, BackendErrorCode error, string? message)
        {
            Value = value;
            Error = error;
            Message = message;
        }

        public T? Value { get; }

        public BackendErrorCode Error { get; }

        public string? Message { get; }

        public bool IsSuccess => Error == BackendErrorCode.None && Value != null;

#pragma warning disable CA1000 // Fabriques statiques sur un type générique : usage voulu.
        public static BackendResult<T> Success(T value)
        {
            return new BackendResult<T>(value ?? throw new ArgumentNullException(nameof(value)), BackendErrorCode.None, null);
        }

        public static BackendResult<T> Failure(BackendErrorCode error, string? message = null)
        {
            if (error == BackendErrorCode.None)
            {
                throw new ArgumentException("Une erreur doit porter un code.", nameof(error));
            }

            return new BackendResult<T>(null, error, message);
        }
#pragma warning restore CA1000
    }

    /// <summary>Profil du joueur (<c>rpc_get_profile</c>).</summary>
    public sealed class PlayerProfile
    {
        public string UserId { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        public int Level { get; set; } = 1;

        /// <summary>Expérience totale cumulée.</summary>
        public long Xp { get; set; }

        /// <summary>Total à atteindre pour le niveau suivant, absent au niveau maximal.</summary>
        public long? XpNextLevel { get; set; }

        public IReadOnlyList<WeaponId> UnlockedWeapons { get; set; } = Array.Empty<WeaponId>();

        public long BestStreak { get; set; }

        public long TotalKills { get; set; }

        /// <summary>Vrai si le compte est exclu des classements par les contrôles de vraisemblance.</summary>
        public bool ExcludedFromLeaderboards { get; set; }
    }

    /// <summary>Menace d'une cellule (<c>rpc_enter_cell</c>).</summary>
    public sealed class CellInfo
    {
        /// <summary>Index H3 de résolution 9.</summary>
        public string Cell { get; set; } = string.Empty;

        /// <summary>De 1 à 5.</summary>
        public int ThreatLevel { get; set; }

        public DateTimeOffset PeriodEndsAt { get; set; }
    }

    /// <summary>Entrée de <c>rpc_request_encounter</c>.</summary>
    public sealed class EncounterRequest
    {
        /// <summary>Index H3, ou chaîne vide si la localisation est refusée.</summary>
        public string Cell { get; set; } = string.Empty;

        public float PlayableAreaM2 { get; set; }

        public DeviceTier DeviceTier { get; set; }

        /// <summary>Vrai quand le joueur est mort depuis sa dernière rencontre réglée par le serveur
        /// sans que celui-ci l'ait appris (mort dans un groupe généré hors connexion) : le serveur
        /// termine la série avant de délivrer la rencontre (ADR 0006).</summary>
        public bool StreakEnded { get; set; }
    }

    public sealed class EncounterRobot
    {
        public uint RobotId { get; set; }

        public RobotType Type { get; set; }
    }

    public sealed class EncounterPickup
    {
        public uint PickupId { get; set; }

        public PickupType Type { get; set; }

        /// <summary>Arme prêtée, pour une caisse d'arme uniquement.</summary>
        public WeaponId? Weapon { get; set; }
    }

    /// <summary>Groupe de robots délivré par le serveur, ou généré localement hors connexion.</summary>
    public sealed class Encounter
    {
        /// <summary>Vide pour une rencontre générée hors connexion.</summary>
        public string EncounterId { get; set; } = string.Empty;

        /// <summary>Graine de la rencontre, toujours inférieure à 2^63.</summary>
        public ulong Seed { get; set; }

        public int ThreatLevel { get; set; }

        public int Wave { get; set; }

        public IReadOnlyList<EncounterRobot> Robots { get; set; } = Array.Empty<EncounterRobot>();

        public IReadOnlyList<EncounterPickup> Pickups { get; set; } = Array.Empty<EncounterPickup>();

        public DateTimeOffset ExpiresAt { get; set; }
    }

    public sealed class EncounterKill
    {
        public uint RobotId { get; set; }

        public WeaponId Weapon { get; set; }

        public bool WeakPoint { get; set; }

        /// <summary>Millisecondes depuis le début de la rencontre.</summary>
        public int AtMs { get; set; }
    }

    /// <summary>Résumé de combat envoyé à <c>rpc_complete_encounter</c>.</summary>
    public sealed class EncounterSummary
    {
        public string EncounterId { get; set; } = string.Empty;

        public int DurationMs { get; set; }

        public int ShotsFired { get; set; }

        public IReadOnlyList<EncounterKill> Kills { get; set; } = Array.Empty<EncounterKill>();

        public int DamageTaken { get; set; }

        public bool Died { get; set; }
    }

    /// <summary>Sortie de <c>rpc_complete_encounter</c> : ce que le serveur a crédité.</summary>
    public sealed class EncounterReward
    {
        public int Points { get; set; }

        public long XpTotal { get; set; }

        public int Level { get; set; }

        public long StreakScore { get; set; }

        public float Multiplier { get; set; }

        public IReadOnlyList<WeaponId> Unlocked { get; set; } = Array.Empty<WeaponId>();
    }

    /// <summary>Sortie de <c>rpc_create_squad</c> et de <c>rpc_join_squad</c>.</summary>
    public sealed class SquadTicket
    {
        public string MatchId { get; set; } = string.Empty;

        /// <summary>Jeton d'entrée, renseigné pour l'hôte seulement.</summary>
        public string JoinToken { get; set; } = string.Empty;

        public DateTimeOffset JoinTokenExpiresAt { get; set; }
    }

    public enum LeaderboardKind
    {
        /// <summary>Somme des points de la semaine.</summary>
        Weekly = 0,

        /// <summary>Plus haut score atteint en une seule série.</summary>
        BestStreak = 1,
    }

    public sealed class LeaderboardEntry
    {
        public long Rank { get; set; }

        public string UserId { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        public long Score { get; set; }
    }

    public sealed class LeaderboardPage
    {
        public LeaderboardKind Kind { get; set; }

        public IReadOnlyList<LeaderboardEntry> Entries { get; set; } = Array.Empty<LeaderboardEntry>();

        /// <summary>Rang du joueur, absent s'il n'est pas classé.</summary>
        public LeaderboardEntry? Own { get; set; }

        /// <summary>Curseur de la page suivante, vide à la dernière page.</summary>
        public string NextCursor { get; set; } = string.Empty;
    }

    /// <summary>
    /// Accès au serveur vu par la simulation (section 6). Implémenté par <c>Game.Net</c> ;
    /// une implémentation hors connexion génère les rencontres localement, sans score.
    /// </summary>
    public interface IBackend
    {
        /// <summary>Faux hors connexion : ni score ni progression.</summary>
        bool IsOnline { get; }

        Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken);

        Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken);

        Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken);

        Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken);

        Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken);

        Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken);

        Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken);
    }
}
