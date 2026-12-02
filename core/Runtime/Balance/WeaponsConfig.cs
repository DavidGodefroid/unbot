using System;
using System.Collections.Generic;
using Game.Core.Contracts;

namespace Game.Core.Balance
{
    /// <summary>Mode de tir d'une arme du joueur.</summary>
    public enum FireMode
    {
        /// <summary>Un tir par appui.</summary>
        Semi = 0,

        /// <summary>Tir continu tant que le bouton est tenu.</summary>
        Auto = 1,
    }

    /// <summary><c>balance/weapons.json</c> : armes du joueur.</summary>
    public sealed class WeaponsConfig
    {
        internal WeaponsConfig(BalanceNode root)
        {
            BalanceNode falloff = root.Object("falloff");
            FalloffEndRangeFactor = falloff.Float("end_range_factor");
            FalloffMinDamageFactor = falloff.Float("min_damage_factor");
            WeakPointMultiplier = root.Float("weak_point_multiplier");
            SwitchTimeSeconds = root.Float("switch_time_s");
            MaxShotDistanceMeters = root.Float("max_shot_distance_m");

            BalanceNode weapons = root.Object("weapons");
            var all = new List<WeaponConfig>();
            foreach (WeaponId id in Enum.GetValues(typeof(WeaponId)))
            {
                all.Add(new WeaponConfig(id, weapons.Object(BalanceNode.JsonName(id))));
            }

            All = all.AsReadOnly();
        }

        /// <summary>Les dégâts baissent jusqu'à ce multiple de la portée utile, puis restent constants.</summary>
        public float FalloffEndRangeFactor { get; }

        /// <summary>Part des dégâts restante à la fin de la baisse.</summary>
        public float FalloffMinDamageFactor { get; }

        public float WeakPointMultiplier { get; }

        public float SwitchTimeSeconds { get; }

        /// <summary>Portée maximale du rayon de tir du joueur (ADR 0002).</summary>
        public float MaxShotDistanceMeters { get; }

        /// <summary>Toutes les armes, dans l'ordre de <see cref="WeaponId"/>.</summary>
        public IReadOnlyList<WeaponConfig> All { get; }

        public WeaponConfig this[WeaponId id]
        {
            get
            {
                // Boucle indexée : un foreach sur l'interface alloue un énumérateur à chaque appel.
                for (int n = 0; n < All.Count; n++)
                {
                    if (All[n].Id == id)
                    {
                        return All[n];
                    }
                }

                throw new ArgumentOutOfRangeException(nameof(id), id, "Arme inconnue.");
            }
        }
    }

    /// <summary>Réglages d'une arme du joueur.</summary>
    public sealed class WeaponConfig
    {
        internal WeaponConfig(WeaponId id, BalanceNode node)
        {
            Id = id;
            Damage = node.Int("damage");
            FireRatePerSecond = node.Float("fire_rate_per_s");
            FireMode = node.Enum<FireMode>("fire_mode");
            Magazine = node.Int("magazine");
            EffectiveRangeMeters = node.Float("effective_range_m");
            ReloadSeconds = node.Float("reload_s");
            BalanceNode spread = node.Object("spread_deg");
            SpreadBaseDegrees = spread.Float("base");
            SpreadPerShotDegrees = spread.Float("per_shot");
            SpreadMaxDegrees = spread.Float("max");
            SpreadZoomedDegrees = spread.NullableFloat("zoomed");
            ZoomFactor = node.Float("zoom_factor");
            ReserveMax = node.NullableInt("reserve_max");
            AmmoCrateRefill = node.Int("ammo_crate_refill");
            UnlockLevel = node.Int("unlock_level");
        }

        public WeaponId Id { get; }

        public int Damage { get; }

        public float FireRatePerSecond { get; }

        public FireMode FireMode { get; }

        public int Magazine { get; }

        public float EffectiveRangeMeters { get; }

        public float ReloadSeconds { get; }

        public float SpreadBaseDegrees { get; }

        /// <summary>Dispersion ajoutée par balle en rafale.</summary>
        public float SpreadPerShotDegrees { get; }

        public float SpreadMaxDegrees { get; }

        /// <summary>Dispersion en zoom, <c>null</c> si l'arme n'a pas de zoom.</summary>
        public float? SpreadZoomedDegrees { get; }

        public float ZoomFactor { get; }

        /// <summary>Réserve maximale, <c>null</c> si elle est illimitée.</summary>
        public int? ReserveMax { get; }

        public int AmmoCrateRefill { get; }

        public int UnlockLevel { get; }
    }
}
