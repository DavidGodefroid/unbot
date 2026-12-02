using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;
using Game.Core.Simulation;

namespace Game.Presentation
{
    /// <summary>État d'un écran qui lit le serveur.</summary>
    public enum LoadState
    {
        Loading = 0,
        Ready = 1,

        /// <summary>Serveur injoignable ou mode hors connexion.</summary>
        Offline = 2,
        Failed = 3,
    }

    public static class LoadStates
    {
        /// <summary>Message d'état, <c>null</c> quand l'écran est prêt.</summary>
        public static string KeyOf(LoadState state)
        {
            return state == LoadState.Loading ? TextKey.ScreenLoading
                : state == LoadState.Offline ? TextKey.ScreenOffline
                : state == LoadState.Failed ? TextKey.ScreenFailed
                : null;
        }
    }

    /// <summary>Une arme de l'écran Profil.</summary>
    public readonly struct ProfileWeapon
    {
        public ProfileWeapon(WeaponId weapon, bool unlocked, int unlockLevel)
        {
            (Weapon, Unlocked, UnlockLevel) = (weapon, unlocked, unlockLevel);
        }

        public WeaponId Weapon { get; }
        public bool Unlocked { get; }
        public int UnlockLevel { get; }
    }

    /// <summary>
    /// Écran Profil (annexe C) : niveau, expérience et progression dans le niveau, armes, records.
    /// Lu par <c>rpc_get_profile</c> ; hors connexion, les valeurs connues de l'appareil, marquées
    /// comme telles (le nombre total de kills n'y est pas connu : −1).
    /// </summary>
    public sealed class ProfileScreen
    {
        private readonly BalanceConfig _config;
        private readonly ProfileWeapon[] _weapons = new ProfileWeapon[3];

        public ProfileScreen(BalanceConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public LoadState State { get; private set; }
        /// <summary>Augmente à chaque changement : la vue ne refait ses textes que s'il bouge.</summary>
        public int Version { get; private set; }
        public int Level { get; private set; }
        public long Xp { get; private set; }
        /// <summary>Expérience encore à gagner pour le niveau suivant ; −1 au niveau maximal.</summary>
        public long XpToNextLevel { get; private set; }
        /// <summary>Remplissage de la barre de niveau, de 0 à 1.</summary>
        public float LevelProgress { get; private set; }
        public IReadOnlyList<ProfileWeapon> Weapons => _weapons;

        public long BestStreak { get; private set; }
        /// <summary>−1 quand il n'est pas connu (hors connexion).</summary>
        public long TotalKills { get; private set; }
        /// <summary>Compte exclu des classements par les contrôles de vraisemblance.</summary>
        public bool ExcludedFromLeaderboards { get; private set; }
        public string DisplayName { get; private set; } = string.Empty;

        public async Task LoadAsync(IBackend backend, GameSimulation simulation, CancellationToken cancellationToken)
        {
            _ = backend ?? throw new ArgumentNullException(nameof(backend));
            _ = simulation ?? throw new ArgumentNullException(nameof(simulation));
            Changed(LoadState.Loading);
            BackendResult<PlayerProfile> result;
            try
            {
                result = await backend.GetProfileAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                result = BackendResult<PlayerProfile>.Failure(BackendErrorCode.Unknown, exception.Message);
            }

            if (result.IsSuccess)
            {
                PlayerProfile p = result.Value;
                Fill(p.Level, p.Xp, p.XpNextLevel, p.UnlockedWeapons, p.BestStreak, p.TotalKills);
                (ExcludedFromLeaderboards, DisplayName) = (p.ExcludedFromLeaderboards, p.DisplayName ?? string.Empty);
                Changed(LoadState.Ready);
                return;
            }

            // Ce que l'appareil sait déjà : prédiction locale, non confirmée.
            var local = new Progression(_config.Progression, _config.Weapons, simulation.TotalXp);
            Fill(simulation.Level, simulation.TotalXp, local.XpNextLevel, simulation.UnlockedWeapons, simulation.BestStreakScore, -1);
            Changed(result.Error == BackendErrorCode.Offline ? LoadState.Offline : LoadState.Failed);
        }

        private void Fill(int level, long xp, long? xpNextLevel, IReadOnlyList<WeaponId> unlocked, long bestStreak, long totalKills)
        {
            var progression = new Progression(_config.Progression, _config.Weapons);
            level = Math.Clamp(level, 1, progression.MaxLevel);
            long start = progression.TotalXpForLevel(level);
            (Level, Xp, BestStreak, TotalKills) = (level, xp, bestStreak, totalKills);
            XpToNextLevel = xpNextLevel.HasValue ? Math.Max(0, xpNextLevel.Value - xp) : -1;
            LevelProgress = xpNextLevel.HasValue && xpNextLevel.Value > start
                ? Math.Clamp((float)(xp - start) / (xpNextLevel.Value - start), 0f, 1f)
                : 1f;
            for (int i = 0; i < _weapons.Length; i++)
            {
                var weapon = (WeaponId)i;
                bool has = false;
                for (int j = 0; unlocked != null && j < unlocked.Count; j++)
                {
                    has |= unlocked[j] == weapon;
                }

                _weapons[i] = new ProfileWeapon(weapon, has, _config.Weapons[weapon].UnlockLevel);
            }
        }

        private void Changed(LoadState state)
        {
            State = state;
            Version++;
        }
    }

    /// <summary>
    /// Écran Classements (annexe C) : hebdomadaire et meilleure série, rang du joueur, pages de
    /// 50 entrées au plus (<c>rpc_get_leaderboard</c>). Une réponse arrivée après un changement
    /// d'onglet est ignorée.
    /// </summary>
    public sealed class LeaderboardScreen
    {
        private readonly List<LeaderboardEntry> _entries = new List<LeaderboardEntry>();
        private readonly IBackend _backend;
        private string _cursor = string.Empty;
        private int _request;

        public LeaderboardScreen(IBackend backend)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        }

        public LeaderboardKind Kind { get; private set; }
        public LoadState State { get; private set; }
        public int Version { get; private set; }
        public IReadOnlyList<LeaderboardEntry> Entries => _entries;

        /// <summary>Rang du joueur ; <c>null</c> s'il n'est pas classé.</summary>
        public LeaderboardEntry Own { get; private set; }
        /// <summary>Une page suivante existe.</summary>
        public bool HasMore => _cursor.Length > 0;

        public static string KindKeyOf(LeaderboardKind kind) => kind == LeaderboardKind.BestStreak ? TextKey.LeaderboardsBestStreak : TextKey.LeaderboardsWeekly;

        /// <summary>Change d'onglet (ou recharge le même) : première page.</summary>
        public Task SelectAsync(LeaderboardKind kind, CancellationToken cancellationToken)
        {
            Kind = kind;
            _entries.Clear();
            (Own, _cursor) = (null, string.Empty);
            return LoadAsync(string.Empty, cancellationToken);
        }

        /// <summary>Page suivante, ajoutée à la suite ; sans effet à la dernière page ou pendant un chargement.</summary>
        public Task LoadMoreAsync(CancellationToken cancellationToken)
        {
            return HasMore && State != LoadState.Loading ? LoadAsync(_cursor, cancellationToken) : Task.CompletedTask;
        }

        private async Task LoadAsync(string cursor, CancellationToken cancellationToken)
        {
            int request = ++_request;
            LeaderboardKind kind = Kind;
            Changed(LoadState.Loading);
            BackendResult<LeaderboardPage> result;
            try
            {
                result = await _backend.GetLeaderboardAsync(kind, cursor, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                result = BackendResult<LeaderboardPage>.Failure(BackendErrorCode.Unknown, exception.Message);
            }

            if (request != _request)
            {
                return;
            }

            if (!result.IsSuccess)
            {
                Changed(result.Error == BackendErrorCode.Offline ? LoadState.Offline : LoadState.Failed);
                return;
            }

            _entries.AddRange(result.Value.Entries ?? Array.Empty<LeaderboardEntry>());
            (Own, _cursor) = (result.Value.Own, result.Value.NextCursor ?? string.Empty);
            Changed(LoadState.Ready);
        }

        private void Changed(LoadState state)
        {
            State = state;
            Version++;
        }
    }
}
