using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Game.Core.Contracts;

namespace Game.Core.Balance
{
    /// <summary><c>balance/spawn.json</c> : budget d'apparition, menace, cellule, scan initial.</summary>
    public sealed class SpawnConfig
    {
        internal SpawnConfig(BalanceNode root)
        {
            var tiers = new List<AreaTierConfig>();
            foreach (BalanceNode tier in root.Objects("area_tiers"))
            {
                tiers.Add(new AreaTierConfig(tier));
            }

            AreaTiers = tiers.AsReadOnly();
            BalanceNode factors = root.Object("budget_factors");
            BudgetPerThreatLevel = factors.Float("per_threat_level");
            BudgetPerPlayerLevel = factors.Float("per_player_level");
            BudgetPlayerLevelCap = factors.Int("player_level_cap");
            BudgetPerGroupInStreak = factors.Float("per_group_in_streak");
            BudgetGroupsInStreakCap = factors.Int("groups_in_streak_cap");
            BudgetPerExtraPlayer = factors.Float("per_extra_player");
            GuaranteedTypes = root.Enums<RobotType>("guaranteed_types");
            NextGroupDelaySeconds = root.Range("next_group_delay_s");
            BalanceNode point = root.Object("spawn_point");
            SpawnMinDistanceMeters = point.Float("min_distance_m");
            SpawnMinDistanceIfVisibleMeters = point.Float("min_distance_if_visible_m");
            SpawnObstacleClearanceMeters = point.Float("obstacle_clearance_m");
            BalanceNode threat = root.Object("threat");
            ThreatMin = threat.Int("min");
            ThreatMax = threat.Int("max");
            ThreatPeriodMinutes = threat.Int("period_minutes");
            ThreatKillsBonusThreshold = threat.Int("kills_bonus_threshold");
            ThreatDefaultWithoutLocation = threat.Int("default_without_location");
            H3Resolution = root.Object("cell").Int("h3_resolution");
            BalanceNode scan = root.Object("scan");
            ScanMinFloorAreaSquareMeters = scan.Float("min_floor_area_m2");
            ScanMinDurationSeconds = scan.Float("min_duration_s");
            ScanHintAfterSeconds = scan.Float("hint_after_s");
        }

        /// <summary>Paliers de surface jouable, du plus petit au plus grand (bornes : ADR 0001, point 11).</summary>
        public IReadOnlyList<AreaTierConfig> AreaTiers { get; }

        public float BudgetPerThreatLevel { get; }

        public float BudgetPerPlayerLevel { get; }

        public int BudgetPlayerLevelCap { get; }

        public float BudgetPerGroupInStreak { get; }

        public int BudgetGroupsInStreakCap { get; }

        public float BudgetPerExtraPlayer { get; }

        /// <summary>Chaque groupe contient au moins un robot de l'un de ces types.</summary>
        public IReadOnlyList<RobotType> GuaranteedTypes { get; }

        public FloatRange NextGroupDelaySeconds { get; }

        public float SpawnMinDistanceMeters { get; }

        public float SpawnMinDistanceIfVisibleMeters { get; }

        public float SpawnObstacleClearanceMeters { get; }

        public int ThreatMin { get; }

        public int ThreatMax { get; }

        public int ThreatPeriodMinutes { get; }

        public int ThreatKillsBonusThreshold { get; }

        public int ThreatDefaultWithoutLocation { get; }

        public int H3Resolution { get; }

        public float ScanMinFloorAreaSquareMeters { get; }

        public float ScanMinDurationSeconds { get; }

        public float ScanHintAfterSeconds { get; }
    }

    /// <summary>Un palier de surface jouable.</summary>
    public sealed class AreaTierConfig
    {
        internal AreaTierConfig(BalanceNode node)
        {
            MaxAreaSquareMeters = node.NullableFloat("max_area_m2");
            BaseBudget = node.Int("base_budget");
            MinRobots = node.Int("min_robots");
            MaxRobots = node.Int("max_robots");
        }

        /// <summary>Borne haute du palier, <c>null</c> pour le dernier (sans limite).</summary>
        public float? MaxAreaSquareMeters { get; }

        public int BaseBudget { get; }

        public int MinRobots { get; }

        public int MaxRobots { get; }
    }

    /// <summary><c>balance/pickups.json</c> : trousses de soin, caisses de munitions et d'armes.</summary>
    public sealed class PickupsConfig
    {
        internal PickupsConfig(BalanceNode root)
        {
            PickupRadiusMeters = root.Float("pickup_radius_m");
            DespawnSeconds = root.Float("despawn_s");
            BalanceNode placement = root.Object("placement");
            IndoorDistanceMeters = placement.Range("indoor_m");
            OutdoorDistanceMeters = placement.Range("outdoor_m");
            OutdoorMinPlayableAreaSquareMeters = placement.Float("outdoor_min_playable_area_m2");
            MaxDistanceMeters = placement.Float("max_distance_m");
            PlacementRetrySeconds = placement.Float("retry_s");
            BalanceNode medkit = root.Object("medkit");
            MedkitHealthBelow = medkit.Int("health_below");
            MedkitMaxActive = medkit.Int("max_active");
            MedkitMinIntervalSeconds = medkit.Float("min_interval_s");
            MedkitHealFraction = medkit.Float("heal_fraction");
            BalanceNode ammo = root.Object("ammo_crate");
            AmmoCrateReserveFractionBelow = ammo.Float("reserve_fraction_below");
            AmmoCrateMaxActive = ammo.Int("max_active");
            BalanceNode crate = root.Object("weapon_crate");
            WeaponCrateChancePerGroup = crate.Float("chance_per_group");
            WeaponCrateMinPlayerLevel = crate.Int("min_player_level");
            WeaponCrateMinGuards = crate.Int("min_guards");
            WeaponCrateGuardType = crate.Enum<RobotType>("guard_type");

            BalanceNode loan = crate.Object("loan_ammo");
            var loanAmmo = new Dictionary<WeaponId, int>();
            foreach (WeaponId id in Enum.GetValues(typeof(WeaponId)))
            {
                string name = BalanceNode.JsonName(id);
                if (loan.Has(name))
                {
                    loanAmmo.Add(id, loan.Int(name));
                }
            }

            WeaponCrateLoanAmmo = new ReadOnlyDictionary<WeaponId, int>(loanAmmo);
        }

        public float PickupRadiusMeters { get; }

        public float DespawnSeconds { get; }

        public FloatRange IndoorDistanceMeters { get; }

        public FloatRange OutdoorDistanceMeters { get; }

        /// <summary>Surface jouable au-delà de laquelle la règle d'extérieur s'applique.</summary>
        public float OutdoorMinPlayableAreaSquareMeters { get; }

        public float MaxDistanceMeters { get; }

        /// <summary>Délai avant une nouvelle recherche de point de placement (ADR 0002).</summary>
        public float PlacementRetrySeconds { get; }

        /// <summary>Une trousse apparaît quand la vie passe sous cette valeur.</summary>
        public int MedkitHealthBelow { get; }

        public int MedkitMaxActive { get; }

        public float MedkitMinIntervalSeconds { get; }

        public float MedkitHealFraction { get; }

        public float AmmoCrateReserveFractionBelow { get; }

        public int AmmoCrateMaxActive { get; }

        public float WeaponCrateChancePerGroup { get; }

        public int WeaponCrateMinPlayerLevel { get; }

        public int WeaponCrateMinGuards { get; }

        public RobotType WeaponCrateGuardType { get; }

        /// <summary>Munitions prêtées avec l'arme d'une caisse ; seules les armes prêtables y figurent.</summary>
        public IReadOnlyDictionary<WeaponId, int> WeaponCrateLoanAmmo { get; }
    }
}
