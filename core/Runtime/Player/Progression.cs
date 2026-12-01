using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Player
{
    /// <summary>
    /// Expérience, niveaux et armes débloquées (docs/spec.md, annexe A, « Progression et classements »).
    /// </summary>
    /// <remarks>
    /// L'expérience gagnée vaut les points marqués, multiplicateur de série compris. Passer du niveau n
    /// au niveau n+1 demande <c>facteur × n</c> points : le total cumulé pour atteindre le niveau L vaut
    /// <c>facteur × L × (L − 1) / 2</c> (300, 900, 1 800… avec un facteur de 300). Au niveau maximal,
    /// l'expérience continue de s'accumuler sans faire monter le niveau.
    /// </remarks>
    public sealed class Progression
    {
        // Précision du taux d'expérience : dix-millièmes, la même que StreakScore. Pas un réglage.
        private const long Scale = 10000;

        private readonly ProgressionConfig _config;
        private readonly WeaponsConfig _weapons;
        private readonly long _xpPerPointScaled;

        /// <param name="config">Réglages de <c>balance/progression.json</c>.</param>
        /// <param name="weapons">Réglages de <c>balance/weapons.json</c> (niveau de déblocage).</param>
        /// <param name="totalXp">Expérience totale déjà acquise (profil). Le niveau en est déduit, sans événement.</param>
        public Progression(ProgressionConfig config, WeaponsConfig weapons, long totalXp = 0)
        {
            if (totalXp < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(totalXp), totalXp, "Expérience négative.");
            }

            _config = config ?? throw new ArgumentNullException(nameof(config));
            _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
            _xpPerPointScaled = (long)Math.Round(_config.XpPerPoint * (double)Scale, MidpointRounding.AwayFromZero);
            TotalXp = totalXp;
            Level = 1;
            while (Level < _config.MaxLevel && TotalXp >= TotalXpForLevel(Level + 1))
            {
                Level++;
            }
        }

        /// <summary>Niveau atteint. Si plusieurs niveaux sont gagnés d'un coup, un appel par niveau, dans l'ordre.</summary>
        public event Action<int>? LevelReached;

        /// <summary>Arme débloquée par le niveau qui vient d'être signalé, dans l'ordre de <see cref="WeaponId"/>.</summary>
        public event Action<WeaponId>? WeaponUnlocked;

        /// <summary>Niveau courant, de 1 au niveau maximal.</summary>
        public int Level { get; private set; }

        public int MaxLevel => _config.MaxLevel;

        /// <summary>Expérience totale cumulée.</summary>
        public long TotalXp { get; private set; }

        /// <summary>Total à atteindre pour le niveau suivant, <c>null</c> au niveau maximal.</summary>
        public long? XpNextLevel => Level < _config.MaxLevel ? TotalXpForLevel(Level + 1) : (long?)null;

        /// <summary>Expérience totale nécessaire pour atteindre <paramref name="level"/> depuis le niveau 1.</summary>
        public long TotalXpForLevel(int level)
        {
            if (level < 1 || level > _config.MaxLevel)
            {
                throw new ArgumentOutOfRangeException(nameof(level), level, "Niveau hors bornes.");
            }

            return (long)_config.XpPerLevelFactor * level * (level - 1) / 2;
        }

        /// <summary>Vrai si l'arme est débloquée par le niveau courant (les armes prêtées sont gérées par l'arsenal).</summary>
        public bool IsUnlocked(WeaponId weapon) => _weapons[weapon].UnlockLevel <= Level;

        /// <summary>
        /// Ajoute l'expérience de points marqués (kill ou assistance) : <c>points × xp_per_point</c>.
        /// Calcul en entiers, comme <see cref="StreakScore"/> : le taux est pris au dix-millième près,
        /// le résultat arrondi à l'entier le plus proche, la demie vers le haut (25 × 1,5 = 37,5 donne 38).
        /// Le total sature à <see cref="long.MaxValue"/> au lieu de déborder.
        /// </summary>
        /// <returns>Expérience gagnée.</returns>
        public long AddPoints(int points)
        {
            if (points < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(points), points, "Points négatifs.");
            }

            long gained = ((points * _xpPerPointScaled) + (Scale / 2)) / Scale;
            TotalXp = gained > long.MaxValue - TotalXp ? long.MaxValue : TotalXp + gained;
            while (Level < _config.MaxLevel && TotalXp >= TotalXpForLevel(Level + 1))
            {
                Level++;
                LevelReached?.Invoke(Level);
                foreach (WeaponConfig weapon in _weapons.All)
                {
                    if (weapon.UnlockLevel == Level)
                    {
                        WeaponUnlocked?.Invoke(weapon.Id);
                    }
                }
            }

            return gained;
        }
    }
}
