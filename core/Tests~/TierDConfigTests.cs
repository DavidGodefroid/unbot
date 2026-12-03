using System;
using System.Collections.Generic;
using System.IO;
using Game.Core.Balance;
using Xunit;

namespace Game.Core.Tests
{
    /// <summary>Chargement de <c>balance/tier_d.json</c> (ADR 0016, point 15) : mêmes règles que les sept autres fichiers.</summary>
    public class TierDConfigTests
    {
        [Fact]
        public void The_real_file_loads_with_the_adr_starting_values()
        {
            TierDConfig tierD = BalanceLoader.LoadTierDFromDirectory(BalanceSpecTests.BalanceDirectory);

            Assert.Equal(1.4f, tierD.EyeHeightMeters);
            Assert.Equal(15f, tierD.ArenaRadiusMeters);
            Assert.Equal(60f, tierD.PlayableAreaSquareMeters);
            Assert.Equal(60f, tierD.CameraVerticalFovDegrees);
            Assert.Equal(1f, tierD.PickupAimSeconds);
            Assert.Equal(1f, tierD.RobotDamageMultiplier);
            Assert.Equal(1f, tierD.MotionPauseWindowSeconds);
            Assert.Equal(1.5f, tierD.MotionPauseAccelStdMps2);
            Assert.Equal(1f, tierD.MotionPauseStillSeconds);
            Assert.Equal(0.5f, tierD.SensorTimeoutSeconds);
            Assert.Equal(0.05f, tierD.MinLuminance);
            Assert.Equal(1f, tierD.DarkSeconds);
        }

        [Fact]
        public void Load_asks_only_for_tier_d_json_and_the_seven_files_are_unchanged()
        {
            var asked = new List<string>();

            BalanceLoader.LoadTierD(name =>
            {
                asked.Add(name);
                return ReadReal(name);
            });

            Assert.Equal("tier_d.json", Assert.Single(asked));
            Assert.Equal("tier_d.json", BalanceLoader.TierDFile);
            Assert.DoesNotContain(BalanceLoader.TierDFile, BalanceLoader.FileNames);
            Assert.Null(BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).TierD);
        }

        [Fact]
        public void WithTierD_keeps_the_seven_files_and_adds_tier_d()
        {
            BalanceConfig config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);
            TierDConfig tierD = BalanceLoader.LoadTierDFromDirectory(BalanceSpecTests.BalanceDirectory);

            BalanceConfig withD = config.WithTierD(tierD);

            Assert.Same(tierD, withD.TierD);
            Assert.Null(config.TierD);
            Assert.Same(config.Player, withD.Player);
            Assert.Same(config.Weapons, withD.Weapons);
            Assert.Same(config.Robots, withD.Robots);
            Assert.Same(config.Spawn, withD.Spawn);
            Assert.Same(config.Pickups, withD.Pickups);
            Assert.Same(config.Progression, withD.Progression);
            Assert.Same(config.Safety, withD.Safety);
            Assert.Throws<ArgumentNullException>(() => config.WithTierD(null!));
        }

        [Fact]
        public void Null_arguments_and_unreadable_files_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => BalanceLoader.LoadTierD(null!));
            Assert.Throws<ArgumentNullException>(() => BalanceLoader.LoadTierDFromDirectory(null!));
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => BalanceLoader.LoadTierD(_ => null!));
            Assert.Equal("tier_d.json", e.File);
            Assert.Null(e.Key);
        }

        [Fact]
        public void Unknown_keys_are_ignored_because_contracts_may_gain_fields()
        {
            TierDConfig tierD = LoadReplacing("\"dark_s\"", "\"added_later\": [1], \"dark_s\"");

            Assert.Equal(1f, tierD.DarkSeconds);
        }

        [Theory]
        [InlineData("\"eye_height_m\": 1.4,", "", "eye_height_m")]
        [InlineData("\"arena_radius_m\": 15.0,", "", "arena_radius_m")]
        [InlineData("\"playable_area_m2\": 60.0,", "", "playable_area_m2")]
        [InlineData("\"camera_vertical_fov_deg\": 60.0,", "", "camera_vertical_fov_deg")]
        [InlineData("\"pickup_aim_s\": 1.0,", "", "pickup_aim_s")]
        [InlineData("\"robot_damage_multiplier\": 1.0,", "", "robot_damage_multiplier")]
        [InlineData("\"window_s\": 1.0,", "", "motion_pause.window_s")]
        [InlineData("\"accel_std_mps2\": 1.5,", "", "motion_pause.accel_std_mps2")]
        [InlineData("\"still_s\": 1.0", "\"x\": 1", "motion_pause.still_s")]
        [InlineData("\"sensor_timeout_s\": 0.5,", "", "sensor_timeout_s")]
        [InlineData("\"min_luminance\": 0.05,", "", "min_luminance")]
        [InlineData("\"dark_s\": 1.0", "\"x\": 1", "dark_s")]
        public void A_missing_key_names_the_file_and_the_key(string find, string replace, string key)
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => LoadReplacing(find, replace));

            Assert.Equal("tier_d.json", e.File);
            Assert.Equal(key, e.Key);
            Assert.Contains("manquante", e.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("\"pickup_aim_s\": 1.0", "\"pickup_aim_s\": \"1\"", "pickup_aim_s")]
        [InlineData("\"robot_damage_multiplier\": 1.0", "\"robot_damage_multiplier\": null", "robot_damage_multiplier")]
        [InlineData("\"playable_area_m2\": 60.0", "\"playable_area_m2\": 1e60", "playable_area_m2")]
        [InlineData("\"motion_pause\": {", "\"motion_pause\": [], \"old\": {", "motion_pause")]
        [InlineData("\"accel_std_mps2\": 1.5", "\"accel_std_mps2\": true", "motion_pause.accel_std_mps2")]
        public void A_wrong_type_names_the_file_and_the_key(string find, string replace, string key)
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => LoadReplacing(find, replace));

            Assert.Equal("tier_d.json", e.File);
            Assert.Equal(key, e.Key);
            Assert.Contains("attendu", e.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Malformed_json_names_the_file()
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => BalanceLoader.LoadTierD(_ => "{\"eye_height_m\": }"));

            Assert.Equal("tier_d.json", e.File);
            Assert.Null(e.Key);
        }

        private static string ReadReal(string name)
        {
            return File.ReadAllText(Path.Combine(BalanceSpecTests.BalanceDirectory, name));
        }

        private static TierDConfig LoadReplacing(string find, string replace)
        {
            string real = ReadReal("tier_d.json");
            int at = real.IndexOf(find, StringComparison.Ordinal);
            Assert.True(at >= 0, $"« {find} » absent de tier_d.json");
            string json = string.Concat(real.AsSpan(0, at), replace, real.AsSpan(at + find.Length));
            return BalanceLoader.LoadTierD(name => name == "tier_d.json" ? json : ReadReal(name));
        }
    }
}
