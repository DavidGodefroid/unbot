using System;
using System.Collections.Generic;
using Game.Core.Contracts;

namespace Game.Core.Balance
{
    /// <summary><c>balance/robots.json</c> : règles communes et réglages par type de robot.</summary>
    public sealed class RobotsConfig
    {
        internal RobotsConfig(BalanceNode root)
        {
            BalanceNode tokens = root.Object("attack_tokens");
            AttackTokensDefault = tokens.Int("default");
            AttackTokensHighThreat = tokens.Int("high_threat");
            HighThreatMinLevel = tokens.Int("high_threat_min_level");
            BalanceNode interrupt = root.Object("interrupt");
            InterruptHealthFraction = interrupt.Float("health_fraction");
            InterruptDurationSeconds = interrupt.Float("duration_s");
            MaxEngageDistanceMeters = root.Float("max_engage_distance_m");
            BalanceNode arrival = root.Object("arrival");
            ArrivalDurationSeconds = arrival.Float("duration_s");
            ArrivalInvulnerableSeconds = arrival.Float("invulnerable_s");
            BalanceNode cover = root.Object("cover");
            CoverSearchRadiusMeters = cover.Float("search_radius_m");
            CoverSidestepMeters = cover.Float("sidestep_m");
            CoverProbeHeightMeters = cover.Float("probe_height_m");
            AimLineLostSeconds = root.Float("aim_line_lost_s");
            BalanceNode reposition = root.Object("reposition");
            RepositionMinDistanceMeters = reposition.Float("min_distance_m");
            FlankAfterSeconds = reposition.Float("flank_after_s");
            DestroyedDurationSeconds = root.Float("destroyed_duration_s");
            TargetSwitchMinSeconds = root.Float("target_switch_min_s");
            BurstIntervalSeconds = root.Float("burst_interval_s");

            BalanceNode robots = root.Object("robots");
            var all = new List<RobotConfig>();
            foreach (RobotType type in Enum.GetValues(typeof(RobotType)))
            {
                all.Add(new RobotConfig(type, robots.Object(BalanceNode.JsonName(type))));
            }

            All = all.AsReadOnly();
        }

        /// <summary>Robots en Visée en même temps, par joueur visé.</summary>
        public int AttackTokensDefault { get; }

        public int AttackTokensHighThreat { get; }

        /// <summary>Menace à partir de laquelle <see cref="AttackTokensHighThreat"/> s'applique.</summary>
        public int HighThreatMinLevel { get; }

        /// <summary>Part de la vie maximale perdue pendant la visée qui interrompt le robot.</summary>
        public float InterruptHealthFraction { get; }

        public float InterruptDurationSeconds { get; }

        public float MaxEngageDistanceMeters { get; }

        public float ArrivalDurationSeconds { get; }

        public float ArrivalInvulnerableSeconds { get; }

        public float CoverSearchRadiusMeters { get; }

        public float CoverSidestepMeters { get; }

        public float CoverProbeHeightMeters { get; }

        public float AimLineLostSeconds { get; }

        public float RepositionMinDistanceMeters { get; }

        public float FlankAfterSeconds { get; }

        public float DestroyedDurationSeconds { get; }

        public float TargetSwitchMinSeconds { get; }

        /// <summary>Intervalle entre deux balles d'une même rafale.</summary>
        public float BurstIntervalSeconds { get; }

        /// <summary>Tous les robots, dans l'ordre de <see cref="RobotType"/>.</summary>
        public IReadOnlyList<RobotConfig> All { get; }

        public RobotConfig this[RobotType type]
        {
            get
            {
                // Boucle indexée : un foreach sur l'interface alloue un énumérateur à chaque appel, et
                // cet indexeur est lu des milliers de fois par pas et par placement de groupe.
                for (int n = 0; n < All.Count; n++)
                {
                    if (All[n].Type == type)
                    {
                        return All[n];
                    }
                }

                throw new ArgumentOutOfRangeException(nameof(type), type, "Type de robot inconnu.");
            }
        }
    }

    /// <summary>Réglages d'un type de robot.</summary>
    public sealed class RobotConfig
    {
        internal RobotConfig(RobotType type, BalanceNode node)
        {
            Type = type;
            BalanceNode body = node.Object("body");
            BodyRadiusMeters = body.Float("radius_m");
            BodyHeightMeters = body.Float("height_m");
            BalanceNode weakPoint = node.Object("weak_point");
            WeakPointRadiusMeters = weakPoint.Float("radius_m");
            WeakPointHeightMeters = weakPoint.Float("height_m");
            MuzzleHeightMeters = node.Float("muzzle_height_m");
            Health = node.Int("health");
            Weapon = node.Text("weapon");
            DamagePerShot = node.Int("damage_per_shot");
            ShotsPerBurst = node.Int("shots_per_burst");
            WeaponRangeMeters = node.NullableFloat("weapon_range_m");
            AimTimeSeconds = node.Float("aim_time_s");
            Points = node.Int("points");
            SpeedMetersPerSecond = node.Float("speed_mps");
            Flies = node.Bool("flies");
            FlightHeightMeters = node.NullableRange("flight_height_m");
            CombatDistanceMeters = node.Range("combat_distance_m");
            PrefersFarthest = node.Bool("prefers_farthest");
            ShotCooldownSeconds = node.Float("shot_cooldown_s");
            SpawnCost = node.Int("spawn_cost");
            MinPlayerLevel = node.Int("min_player_level");
            MinThreatOverride = node.NullableInt("min_threat_override");
            UsesCover = node.Bool("uses_cover");
            Interruptible = node.Bool("interruptible");
            Repositions = node.Bool("repositions");
            RelocateAfterShots = node.NullableInt("relocate_after_shots");
        }

        public RobotType Type { get; }

        /// <summary>Volume de touche : cylindre vertical (ADR 0001).</summary>
        public float BodyRadiusMeters { get; }

        public float BodyHeightMeters { get; }

        /// <summary>Point faible : sphère de ce rayon, à cette hauteur.</summary>
        public float WeakPointRadiusMeters { get; }

        public float WeakPointHeightMeters { get; }

        public float MuzzleHeightMeters { get; }

        public int Health { get; }

        /// <summary>Nom de l'arme du robot (<c>PISTOL</c>, <c>SHOTGUN</c>, …) : pas un <c>WeaponId</c>, qui ne liste que les armes du joueur.</summary>
        public string Weapon { get; }

        public int DamagePerShot { get; }

        public int ShotsPerBurst { get; }

        /// <summary>Portée propre à l'arme, <c>null</c> si seule la distance d'engagement commune s'applique.</summary>
        public float? WeaponRangeMeters { get; }

        public float AimTimeSeconds { get; }

        public int Points { get; }

        public float SpeedMetersPerSecond { get; }

        public bool Flies { get; }

        /// <summary>Hauteur de vol, <c>null</c> pour un robot au sol.</summary>
        public FloatRange? FlightHeightMeters { get; }

        public FloatRange CombatDistanceMeters { get; }

        /// <summary>Vise la plus grande distance de combat disponible.</summary>
        public bool PrefersFarthest { get; }

        /// <summary>Pause entre deux tirs (entre deux rafales pour le Soldat).</summary>
        public float ShotCooldownSeconds { get; }

        public int SpawnCost { get; }

        public int MinPlayerLevel { get; }

        /// <summary>Menace à partir de laquelle le robot apparaît quel que soit le niveau du joueur, ou <c>null</c>.</summary>
        public int? MinThreatOverride { get; }

        public bool UsesCover { get; }

        public bool Interruptible { get; }

        public bool Repositions { get; }

        /// <summary>Nombre de tirs après lequel le robot change de poste, ou <c>null</c>.</summary>
        public int? RelocateAfterShots { get; }
    }
}
