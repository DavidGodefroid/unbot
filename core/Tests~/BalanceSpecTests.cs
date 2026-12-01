using System;
using System.IO;
using System.Linq;
using Game.Core.Balance;
using Game.Core.Contracts;
using Xunit;

namespace Game.Core.Tests
{
    /// <summary>
    /// Test exigé par les annexes D et G de docs/spec.md : chaque valeur chiffrée de la section 2
    /// et de l'annexe A se retrouve dans balance/*.json. Les valeurs attendues sont celles de la
    /// spec, écrites en clair ; un test par ligne de tableau ou par puce.
    /// </summary>
    public class BalanceSpecTests
    {
        internal static readonly string BalanceDirectory = FindRepoDirectory("balance");

        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceDirectory);

        // ---- Section 2, « Armes du joueur » ----

        [Theory]
        [InlineData(WeaponId.Pistol, 20, 3f, FireMode.Semi, 1f, 12, 15f, 1)]
        [InlineData(WeaponId.AssaultRifle, 14, 9f, FireMode.Auto, 1f, 30, 30f, 3)]
        [InlineData(WeaponId.SniperRifle, 120, 0.7f, FireMode.Semi, 3f, 5, 80f, 8)]
        public void S2_weapons_table(
            WeaponId id, int damage, float ratePerSecond, FireMode mode, float zoom, int magazine, float rangeMeters, int unlockLevel)
        {
            WeaponConfig weapon = Config.Weapons[id];

            Assert.Equal(id, weapon.Id);
            Assert.Equal(damage, weapon.Damage);
            Assert.Equal(ratePerSecond, weapon.FireRatePerSecond);
            Assert.Equal(mode, weapon.FireMode);
            Assert.Equal(zoom, weapon.ZoomFactor);
            Assert.Equal(magazine, weapon.Magazine);
            Assert.Equal(rangeMeters, weapon.EffectiveRangeMeters);
            Assert.Equal(unlockLevel, weapon.UnlockLevel);
        }

        // ---- Section 2, « Robots » ----

        [Theory]
        [InlineData(RobotType.Scout, 40, "PISTOL", 1, 8, 1.2f, 10)]
        [InlineData(RobotType.Soldier, 100, "ASSAULT_RIFLE", 3, 6, 1.0f, 25)]
        [InlineData(RobotType.Brute, 250, "SHOTGUN", 1, 30, 0.8f, 60)]
        [InlineData(RobotType.Marksman, 80, "SNIPER_RIFLE", 1, 45, 2.0f, 100)]
        public void S2_robots_table(
            RobotType type, int health, string weapon, int shotsPerBurst, int damagePerShot, float aimSeconds, int points)
        {
            RobotConfig robot = Config.Robots[type];

            Assert.Equal(type, robot.Type);
            Assert.Equal(health, robot.Health);
            Assert.Equal(weapon, robot.Weapon);
            Assert.Equal(shotsPerBurst, robot.ShotsPerBurst);
            Assert.Equal(damagePerShot, robot.DamagePerShot);
            Assert.Equal(aimSeconds, robot.AimTimeSeconds);
            Assert.Equal(points, robot.Points);
        }

        [Fact]
        public void S2_brute_shotgun_reaches_6_m_and_other_robots_have_no_weapon_range()
        {
            Assert.Equal(6f, Config.Robots[RobotType.Brute].WeaponRangeMeters);
            Assert.Null(Config.Robots[RobotType.Scout].WeaponRangeMeters);
            Assert.Null(Config.Robots[RobotType.Soldier].WeaponRangeMeters);
            Assert.Null(Config.Robots[RobotType.Marksman].WeaponRangeMeters);
        }

        [Fact]
        public void S2_streak_adds_10_percent_per_kill_capped_at_x3()
        {
            Assert.Equal(0.10f, Config.Player.StreakBonusPerKill);
            Assert.Equal(3f, Config.Player.StreakMaxMultiplier);
        }

        // ---- Section 2, « Vie, soin, mort » ----

        [Fact]
        public void S2_health_100_regen_5_per_second_after_4_s_capped_at_50()
        {
            Assert.Equal(100, Config.Player.MaxHealth);
            Assert.Equal(4f, Config.Player.RegenDelaySeconds);
            Assert.Equal(5f, Config.Player.RegenRatePerSecond);
            Assert.Equal(50, Config.Player.RegenCap);
        }

        [Fact]
        public void S2_medkit_heals_everything_at_3_to_8_m_indoor_15_to_50_m_outdoor_picked_within_1_5_m()
        {
            Assert.Equal(1f, Config.Pickups.MedkitHealFraction);
            Assert.Equal(3f, Config.Pickups.IndoorDistanceMeters.Min);
            Assert.Equal(8f, Config.Pickups.IndoorDistanceMeters.Max);
            Assert.Equal(15f, Config.Pickups.OutdoorDistanceMeters.Min);
            Assert.Equal(50f, Config.Pickups.OutdoorDistanceMeters.Max);
            Assert.Equal(1.5f, Config.Pickups.PickupRadiusMeters);
        }

        [Fact]
        public void S2_weapon_crates_are_guarded_by_at_least_one_soldier()
        {
            Assert.Equal(1, Config.Pickups.WeaponCrateMinGuards);
            Assert.Equal(RobotType.Soldier, Config.Pickups.WeaponCrateGuardType);
        }

        [Fact]
        public void S2_solo_death_60_s_recovery()
        {
            Assert.Equal(60f, Config.Player.SoloRecoverySeconds);
        }

        [Fact]
        public void S2_coop_death_downed_45_s_revive_3_s_within_2_m()
        {
            Assert.Equal(45f, Config.Player.DownedDurationSeconds);
            Assert.Equal(3f, Config.Player.ReviveHoldSeconds);
            Assert.Equal(2f, Config.Player.ReviveRadiusMeters);
        }

        // ---- Section 2, « Monde permanent » ----

        [Fact]
        public void S2_threat_level_changes_every_30_minutes()
        {
            Assert.Equal(30, Config.Spawn.ThreatPeriodMinutes);
        }

        [Theory]
        [InlineData(0, 20f, 2, 3)]
        [InlineData(1, 100f, 4, 6)]
        [InlineData(2, null, 6, 12)]
        public void S2_group_size_by_playable_area(int tier, float? maxAreaSquareMeters, int minRobots, int maxRobots)
        {
            Assert.Equal(3, Config.Spawn.AreaTiers.Count);
            Assert.Equal(maxAreaSquareMeters, Config.Spawn.AreaTiers[tier].MaxAreaSquareMeters);
            Assert.Equal(minRobots, Config.Spawn.AreaTiers[tier].MinRobots);
            Assert.Equal(maxRobots, Config.Spawn.AreaTiers[tier].MaxRobots);
        }

        [Fact]
        public void S2_next_group_arrives_after_20_to_40_s()
        {
            Assert.Equal(20f, Config.Spawn.NextGroupDelaySeconds.Min);
            Assert.Equal(40f, Config.Spawn.NextGroupDelaySeconds.Max);
        }

        // ---- Section 2, « Solo et escouade » ----

        [Fact]
        public void S2_squad_of_2_to_4_players_assist_bonus_30_percent()
        {
            Assert.Equal(2, Config.Player.SquadMinPlayers);
            Assert.Equal(4, Config.Player.SquadMaxPlayers);
            Assert.Equal(0.30f, Config.Player.AssistBonus);
        }

        // ---- Annexe A, « Joueur et armes » ----

        [Theory]
        [InlineData(WeaponId.Pistol, 1.2f, 1f, 0f, 1f, null, null, 0)]
        [InlineData(WeaponId.AssaultRifle, 2.0f, 2f, 0.3f, 5f, null, 180, 60)]
        [InlineData(WeaponId.SniperRifle, 2.8f, 3f, 0f, 3f, 0.1f, 30, 10)]
        public void A_weapons_table(
            WeaponId id, float reloadSeconds, float spread, float spreadPerShot, float spreadMax, float? spreadZoomed, int? reserveMax, int crateRefill)
        {
            WeaponConfig weapon = Config.Weapons[id];

            Assert.Equal(reloadSeconds, weapon.ReloadSeconds);
            Assert.Equal(spread, weapon.SpreadBaseDegrees);
            Assert.Equal(spreadPerShot, weapon.SpreadPerShotDegrees);
            Assert.Equal(spreadMax, weapon.SpreadMaxDegrees);
            Assert.Equal(spreadZoomed, weapon.SpreadZoomedDegrees);
            Assert.Equal(reserveMax, weapon.ReserveMax);
            Assert.Equal(crateRefill, weapon.AmmoCrateRefill);
        }

        [Fact]
        public void A_damage_falls_to_50_percent_at_twice_the_range()
        {
            Assert.Equal(2f, Config.Weapons.FalloffEndRangeFactor);
            Assert.Equal(0.5f, Config.Weapons.FalloffMinDamageFactor);
        }

        [Fact]
        public void A_weak_point_doubles_damage()
        {
            Assert.Equal(2f, Config.Weapons.WeakPointMultiplier);
        }

        [Fact]
        public void A_weapon_switch_takes_0_5_s()
        {
            Assert.Equal(0.5f, Config.Weapons.SwitchTimeSeconds);
        }

        // ---- Annexe A, « Robots » ----

        [Theory]
        [InlineData(RobotType.Scout, 2.5f, 3f, 8f, false, 2.5f, 1, 1, null, false, null)]
        [InlineData(RobotType.Soldier, 1.4f, 4f, 12f, false, 3.0f, 2, 1, null, true, null)]
        [InlineData(RobotType.Brute, 0.9f, 0f, 5f, false, 2.0f, 4, 2, null, false, null)]
        [InlineData(RobotType.Marksman, 1.0f, 0f, 12f, true, 5.0f, 4, 4, 3, true, 2)]
        public void A_robots_table(
            RobotType type,
            float speed,
            float combatMin,
            float combatMax,
            bool prefersFarthest,
            float shotCooldownSeconds,
            int spawnCost,
            int minPlayerLevel,
            int? minThreatOverride,
            bool usesCover,
            int? relocateAfterShots)
        {
            RobotConfig robot = Config.Robots[type];

            Assert.Equal(speed, robot.SpeedMetersPerSecond);
            Assert.Equal(combatMin, robot.CombatDistanceMeters.Min);
            Assert.Equal(combatMax, robot.CombatDistanceMeters.Max);
            Assert.Equal(prefersFarthest, robot.PrefersFarthest);
            Assert.Equal(shotCooldownSeconds, robot.ShotCooldownSeconds);
            Assert.Equal(spawnCost, robot.SpawnCost);
            Assert.Equal(minPlayerLevel, robot.MinPlayerLevel);
            Assert.Equal(minThreatOverride, robot.MinThreatOverride);
            Assert.Equal(usesCover, robot.UsesCover);
            Assert.Equal(relocateAfterShots, robot.RelocateAfterShots);
        }

        [Fact]
        public void A_only_the_scout_flies_between_1_5_and_2_5_m()
        {
            RobotConfig scout = Config.Robots[RobotType.Scout];

            Assert.True(scout.Flies);
            Assert.Equal(1.5f, scout.FlightHeightMeters!.Min);
            Assert.Equal(2.5f, scout.FlightHeightMeters!.Max);
            foreach (RobotType type in new[] { RobotType.Soldier, RobotType.Brute, RobotType.Marksman })
            {
                Assert.False(Config.Robots[type].Flies);
                Assert.Null(Config.Robots[type].FlightHeightMeters);
            }
        }

        [Fact]
        public void A_attack_tokens_2_then_3_when_threat_is_4_or_5()
        {
            Assert.Equal(2, Config.Robots.AttackTokensDefault);
            Assert.Equal(3, Config.Robots.AttackTokensHighThreat);
            Assert.Equal(4, Config.Robots.HighThreatMinLevel);
            Assert.Equal(5, Config.Spawn.ThreatMax);
        }

        [Fact]
        public void A_aim_is_interrupted_0_5_s_after_losing_30_percent_health_except_the_brute()
        {
            Assert.Equal(0.30f, Config.Robots.InterruptHealthFraction);
            Assert.Equal(0.5f, Config.Robots.InterruptDurationSeconds);
            Assert.False(Config.Robots[RobotType.Brute].Interruptible);
            Assert.True(Config.Robots[RobotType.Scout].Interruptible);
            Assert.True(Config.Robots[RobotType.Soldier].Interruptible);
            Assert.True(Config.Robots[RobotType.Marksman].Interruptible);
        }

        // ---- Annexe A, « Budget d'apparition » ----

        [Theory]
        [InlineData(0, 20f, 3, 3)]
        [InlineData(1, 100f, 6, 6)]
        [InlineData(2, null, 10, 12)]
        public void A_spawn_budget_table(int tier, float? maxAreaSquareMeters, int baseBudget, int maxRobots)
        {
            AreaTierConfig config = Config.Spawn.AreaTiers[tier];

            Assert.Equal(maxAreaSquareMeters, config.MaxAreaSquareMeters);
            Assert.Equal(baseBudget, config.BaseBudget);
            Assert.Equal(maxRobots, config.MaxRobots);
        }

        [Fact]
        public void A_budget_formula_factors()
        {
            Assert.Equal(0.15f, Config.Spawn.BudgetPerThreatLevel);
            Assert.Equal(0.05f, Config.Spawn.BudgetPerPlayerLevel);
            Assert.Equal(20, Config.Spawn.BudgetPlayerLevelCap);
            Assert.Equal(0.10f, Config.Spawn.BudgetPerGroupInStreak);
            Assert.Equal(10, Config.Spawn.BudgetGroupsInStreakCap);
            Assert.Equal(0.60f, Config.Spawn.BudgetPerExtraPlayer);
        }

        [Fact]
        public void A_each_group_has_at_least_one_scout_or_soldier()
        {
            Assert.Equal(new[] { RobotType.Scout, RobotType.Soldier }, Config.Spawn.GuaranteedTypes);
        }

        // ---- Annexe A, « Objets » ----

        [Fact]
        public void A_medkit_below_60_health_one_at_a_time_45_s_apart()
        {
            Assert.Equal(60, Config.Pickups.MedkitHealthBelow);
            Assert.Equal(1, Config.Pickups.MedkitMaxActive);
            Assert.Equal(45f, Config.Pickups.MedkitMinIntervalSeconds);
        }

        [Fact]
        public void A_ammo_crate_below_25_percent_reserve_one_at_a_time()
        {
            Assert.Equal(0.25f, Config.Pickups.AmmoCrateReserveFractionBelow);
            Assert.Equal(1, Config.Pickups.AmmoCrateMaxActive);
        }

        [Fact]
        public void A_weapon_crate_10_percent_per_group_from_level_2_lends_60_or_10_rounds()
        {
            Assert.Equal(0.10f, Config.Pickups.WeaponCrateChancePerGroup);
            Assert.Equal(2, Config.Pickups.WeaponCrateMinPlayerLevel);
            Assert.Equal(2, Config.Pickups.WeaponCrateLoanAmmo.Count);
            Assert.Equal(60, Config.Pickups.WeaponCrateLoanAmmo[WeaponId.AssaultRifle]);
            Assert.Equal(10, Config.Pickups.WeaponCrateLoanAmmo[WeaponId.SniperRifle]);
        }

        [Fact]
        public void A_pickups_despawn_after_120_s()
        {
            Assert.Equal(120f, Config.Pickups.DespawnSeconds);
        }

        // ---- Annexe A, « Progression et classements » ----

        [Fact]
        public void A_experience_equals_points()
        {
            Assert.Equal(1f, Config.Progression.XpPerPoint);
        }

        [Fact]
        public void A_level_n_costs_300_times_n_up_to_level_30()
        {
            Assert.Equal(300, Config.Progression.XpPerLevelFactor);
            Assert.Equal(30, Config.Progression.MaxLevel);
        }

        [Fact]
        public void A_weekly_leaderboard_resets_monday_at_midnight_utc()
        {
            Assert.Equal("0 0 * * 1", Config.Progression.WeeklyResetCronUtc);
        }

        // ---- Annexe A, « Scan initial » ----

        [Fact]
        public void A_scan_ends_after_4_m2_and_3_s_hint_after_15_s()
        {
            Assert.Equal(4f, Config.Spawn.ScanMinFloorAreaSquareMeters);
            Assert.Equal(3f, Config.Spawn.ScanMinDurationSeconds);
            Assert.Equal(15f, Config.Spawn.ScanHintAfterSeconds);
        }

        // ---- Hors tableaux : valeurs de l'ADR 0001 et des autres sections ----
        // Ces assertions vérifient que chaque propriété lit bien sa clé (valeurs du fichier, pas de la spec).

        [Fact]
        public void Other_player_and_safety_values_map_to_their_keys()
        {
            Assert.Equal(15f, Config.Player.SquadRadiusMeters);
            Assert.Equal(15f, Config.Safety.SpeedPauseKmh);
            Assert.Equal(3f, Config.Safety.SpeedPauseDurationSeconds);
            Assert.Equal(30, Config.Safety.BreakReminderMinutes);
            Assert.Equal(0.5f, Config.Safety.SpeakerVolumeFactor);
            Assert.Equal(12, Config.Safety.MaxRobotsOnScreen);
        }

        [Fact]
        public void Other_robot_values_map_to_their_keys()
        {
            RobotsConfig robots = Config.Robots;

            Assert.Equal(12f, robots.MaxEngageDistanceMeters);
            Assert.Equal(1.5f, robots.ArrivalDurationSeconds);
            Assert.Equal(0.5f, robots.ArrivalInvulnerableSeconds);
            Assert.Equal(4f, robots.CoverSearchRadiusMeters);
            Assert.Equal(0.6f, robots.CoverSidestepMeters);
            Assert.Equal(1f, robots.CoverProbeHeightMeters);
            Assert.Equal(0.5f, robots.AimLineLostSeconds);
            Assert.Equal(2f, robots.RepositionMinDistanceMeters);
            Assert.Equal(6f, robots.FlankAfterSeconds);
            Assert.Equal(1f, robots.DestroyedDurationSeconds);
            Assert.Equal(4f, robots.TargetSwitchMinSeconds);
            Assert.Equal(0.15f, robots.BurstIntervalSeconds);
        }

        [Theory]
        [InlineData(RobotType.Scout, 0.3f, 0.4f, 0.1f, 0.2f, 0.2f, true)]
        [InlineData(RobotType.Soldier, 0.35f, 1.7f, 0.12f, 1.55f, 1.3f, true)]
        [InlineData(RobotType.Brute, 0.6f, 2.1f, 0.15f, 1.4f, 1.2f, false)]
        [InlineData(RobotType.Marksman, 0.35f, 1.7f, 0.1f, 1.55f, 1.4f, true)]
        public void Other_robot_shapes_map_to_their_keys(
            RobotType type, float bodyRadius, float bodyHeight, float weakRadius, float weakHeight, float muzzleHeight, bool repositions)
        {
            RobotConfig robot = Config.Robots[type];

            Assert.Equal(bodyRadius, robot.BodyRadiusMeters);
            Assert.Equal(bodyHeight, robot.BodyHeightMeters);
            Assert.Equal(weakRadius, robot.WeakPointRadiusMeters);
            Assert.Equal(weakHeight, robot.WeakPointHeightMeters);
            Assert.Equal(muzzleHeight, robot.MuzzleHeightMeters);
            Assert.Equal(repositions, robot.Repositions);
        }

        [Fact]
        public void Other_spawn_and_pickup_values_map_to_their_keys()
        {
            SpawnConfig spawn = Config.Spawn;

            Assert.Equal(3f, spawn.SpawnMinDistanceMeters);
            Assert.Equal(4f, spawn.SpawnMinDistanceIfVisibleMeters);
            Assert.Equal(0.5f, spawn.SpawnObstacleClearanceMeters);
            Assert.Equal(1, spawn.ThreatMin);
            Assert.Equal(50, spawn.ThreatKillsBonusThreshold);
            Assert.Equal(2, spawn.ThreatDefaultWithoutLocation);
            Assert.Equal(9, spawn.H3Resolution);
            Assert.Equal(100f, Config.Pickups.OutdoorMinPlayableAreaSquareMeters);
            Assert.Equal(50f, Config.Pickups.MaxDistanceMeters);
        }

        [Fact]
        public void Adr_0002_defaults_map_to_their_keys()
        {
            Assert.Equal(50, Config.Player.ReviveHealth);
            Assert.Equal(1f, Config.Pickups.PlacementRetrySeconds);
            Assert.Equal(200f, Config.Weapons.MaxShotDistanceMeters);
        }

        [Fact]
        public void Other_progression_values_map_to_their_keys()
        {
            ProgressionConfig progression = Config.Progression;

            Assert.Equal(60, progression.EncounterTtlMinutes);
            Assert.Equal(30, progression.MaxRequestsPerHour);
            Assert.Equal(3, progression.FailuresBeforeExclusion);
            Assert.Equal(24, progression.FailureWindowHours);
            Assert.Equal(24, progression.CellRetentionHours);
            Assert.Equal(7, progression.CellStateRetentionDays);
        }

        [Fact]
        public void Every_weapon_and_robot_of_the_contracts_is_configured()
        {
            Assert.Equal(Enum.GetValues<WeaponId>(), Config.Weapons.All.Select(w => w.Id));
            Assert.Equal(Enum.GetValues<RobotType>(), Config.Robots.All.Select(r => r.Type));
        }

        private static string FindRepoDirectory(string relative)
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, relative, "schema")))
            {
                dir = dir.Parent;
            }

            Assert.True(dir != null, $"{relative}/ introuvable depuis {AppContext.BaseDirectory}");
            return Path.Combine(dir!.FullName, relative);
        }
    }
}
