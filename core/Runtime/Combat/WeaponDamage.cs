using Game.Core.Balance;

namespace Game.Core.Combat
{
    /// <summary>Dégâts d'une balle du joueur (docs/spec.md, annexe A, « Joueur et armes »).</summary>
    public static class WeaponDamage
    {
        /// <summary>
        /// Part des dégâts conservée à <paramref name="distanceMeters"/> : 1 jusqu'à la portée utile,
        /// baisse linéaire jusqu'au plancher à <c>FalloffEndRangeFactor</c> fois la portée, puis plancher.
        /// </summary>
        public static float FalloffFactor(WeaponsConfig weapons, WeaponConfig weapon, float distanceMeters)
        {
            float start = weapon.EffectiveRangeMeters;
            float end = start * weapons.FalloffEndRangeFactor;
            if (distanceMeters <= start)
            {
                return 1f;
            }

            if (distanceMeters >= end)
            {
                return weapons.FalloffMinDamageFactor;
            }

            float t = (distanceMeters - start) / (end - start);
            return 1f + ((weapons.FalloffMinDamageFactor - 1f) * t);
        }

        /// <summary>
        /// Dégâts d'une balle : base de l'arme, baisse selon la distance, multiplicateur du point faible.
        /// Non arrondis : l'arrondi éventuel revient à celui qui tient la vie du robot.
        /// </summary>
        public static float Compute(WeaponsConfig weapons, WeaponConfig weapon, float distanceMeters, bool weakPoint)
        {
            float damage = weapon.Damage * FalloffFactor(weapons, weapon, distanceMeters);
            return weakPoint ? damage * weapons.WeakPointMultiplier : damage;
        }
    }
}
