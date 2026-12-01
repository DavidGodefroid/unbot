using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Game.Core.Balance;
using Game.Core.Contracts;
using Xunit;

namespace Game.Core.Tests
{
    public class BalanceLoaderTests
    {
        private static readonly string[] SevenFiles =
        {
            "pickups.json", "player.json", "progression.json", "robots.json", "safety.json", "spawn.json", "weapons.json",
        };

        [Fact]
        public void The_seven_real_files_load()
        {
            BalanceConfig config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

            Assert.Equal(7, BalanceLoader.FileNames.Count);
            Assert.All(BalanceLoader.FileNames, name => Assert.True(File.Exists(Path.Combine(BalanceSpecTests.BalanceDirectory, name)), name));
            Assert.NotNull(config.Player);
            Assert.NotNull(config.Weapons);
            Assert.NotNull(config.Robots);
            Assert.NotNull(config.Spawn);
            Assert.NotNull(config.Pickups);
            Assert.NotNull(config.Progression);
            Assert.NotNull(config.Safety);
        }

        [Fact]
        public void Load_asks_for_each_file_once_by_name()
        {
            var asked = new List<string>();

            BalanceLoader.Load(name =>
            {
                asked.Add(name);
                return ReadReal(name);
            });

            asked.Sort(StringComparer.Ordinal);
            Assert.Equal(SevenFiles, asked);
        }

        [Fact]
        public void Numbers_load_whatever_the_current_culture()
        {
            CultureInfo before = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("fr-FR");
            try
            {
                Assert.Equal(1.2f, LoadWith("player.json", ReadReal("player.json")).Weapons[WeaponId.Pistol].ReloadSeconds);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = before;
            }
        }

        [Fact]
        public void Unknown_keys_are_ignored_because_contracts_may_gain_fields()
        {
            BalanceConfig config = LoadReplacing("safety.json", "\"break_reminder_minutes\"", "\"added_later\": {\"x\": [1]}, \"break_reminder_minutes\"");

            Assert.Equal(30, config.Safety.BreakReminderMinutes);
        }

        [Fact]
        public void Collections_are_read_only()
        {
            BalanceConfig config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

            Assert.Throws<NotSupportedException>(() => ((IList<AreaTierConfig>)config.Spawn.AreaTiers).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<RobotType>)config.Spawn.GuaranteedTypes).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<WeaponConfig>)config.Weapons.All).Clear());
            Assert.Throws<NotSupportedException>(() => ((IDictionary<WeaponId, int>)config.Pickups.WeaponCrateLoanAmmo).Clear());
        }

        [Fact]
        public void Undefined_enum_values_are_rejected_by_the_indexers()
        {
            BalanceConfig config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

            Assert.Throws<ArgumentOutOfRangeException>(() => config.Weapons[(WeaponId)99]);
            Assert.Throws<ArgumentOutOfRangeException>(() => config.Robots[(RobotType)99]);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => BalanceLoader.Load(null!));
            Assert.Throws<ArgumentNullException>(() => BalanceLoader.LoadFromDirectory(null!));
        }

        [Fact]
        public void A_file_that_cannot_be_read_is_named()
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(
                () => BalanceLoader.Load(name => name == "spawn.json" ? null! : ReadReal(name)));

            Assert.Equal("spawn.json", e.File);
            Assert.Null(e.Key);
            Assert.Contains("spawn.json", e.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Malformed_json_names_the_file_and_the_position()
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(
                () => LoadWith("safety.json", "{\n  \"speed_pause\": {,\n}"));

            Assert.Equal("safety.json", e.File);
            Assert.Null(e.Key);
            Assert.Contains("safety.json", e.Message, StringComparison.Ordinal);
            Assert.Contains("(ligne 2, colonne 19)", e.Message, StringComparison.Ordinal);
            Assert.IsType<FormatException>(e.InnerException);
        }

        [Fact]
        public void A_root_that_is_not_an_object_is_rejected()
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => LoadWith("player.json", "[1, 2]"));

            Assert.Equal("player.json", e.File);
            Assert.Contains("objet", e.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("player.json", "\"max_health\": 100,", "", "max_health")]
        [InlineData("player.json", "\"delay_s\": 4.0,", "", "regen.delay_s")]
        [InlineData("weapons.json", "\"damage\": 120,", "", "weapons.SNIPER_RIFLE.damage")]
        [InlineData("weapons.json", "\"SNIPER_RIFLE\"", "\"RAILGUN\"", "weapons.SNIPER_RIFLE")]
        [InlineData("robots.json", "\"relocate_after_shots\": 2", "\"x\": 2", "robots.MARKSMAN.relocate_after_shots")]
        [InlineData("spawn.json", "\"base_budget\": 6,", "", "area_tiers[1].base_budget")]
        [InlineData("pickups.json", "\"loan_ammo\"", "\"loan\"", "weapon_crate.loan_ammo")]
        public void A_missing_key_names_the_file_and_the_key(string file, string find, string replace, string key)
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => LoadReplacing(file, find, replace));

            Assert.Equal(file, e.File);
            Assert.Equal(key, e.Key);
            Assert.Contains(file, e.Message, StringComparison.Ordinal);
            Assert.Contains("« " + key + " »", e.Message, StringComparison.Ordinal);
            Assert.Contains("manquante", e.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("player.json", "\"max_health\": 100", "\"max_health\": \"100\"", "max_health")]
        [InlineData("player.json", "\"max_health\": 100", "\"max_health\": 100.5", "max_health")]
        [InlineData("player.json", "\"max_health\": 100", "\"max_health\": 3000000000", "max_health")]
        [InlineData("player.json", "\"max_health\": 100", "\"max_health\": null", "max_health")]
        [InlineData("player.json", "\"assist_bonus\": 0.3", "\"assist_bonus\": true", "assist_bonus")]
        [InlineData("player.json", "\"assist_bonus\": 0.3", "\"assist_bonus\": 1e60", "assist_bonus")]
        [InlineData("player.json", "\"regen\": {", "\"regen\": [], \"old\": {", "regen")]
        [InlineData("weapons.json", "\"reserve_max\": 180", "\"reserve_max\": \"many\"", "weapons.ASSAULT_RIFLE.reserve_max")]
        [InlineData("weapons.json", "\"zoomed\": 0.1", "\"zoomed\": false", "weapons.SNIPER_RIFLE.spread_deg.zoomed")]
        [InlineData("weapons.json", "\"fire_mode\": \"AUTO\"", "\"fire_mode\": \"BURST\"", "weapons.ASSAULT_RIFLE.fire_mode")]
        [InlineData("weapons.json", "\"fire_mode\": \"AUTO\"", "\"fire_mode\": 2", "weapons.ASSAULT_RIFLE.fire_mode")]
        [InlineData("robots.json", "\"flies\": true", "\"flies\": 1", "robots.SCOUT.flies")]
        [InlineData("robots.json", "\"weapon\": \"SHOTGUN\"", "\"weapon\": null", "robots.BRUTE.weapon")]
        [InlineData("robots.json", "\"flight_height_m\": {", "\"flight_height_m\": 2, \"old\": {", "robots.SCOUT.flight_height_m")]
        [InlineData("spawn.json", "\"area_tiers\": [", "\"area_tiers\": {}, \"old\": [", "area_tiers")]
        [InlineData("spawn.json", "\"SOLDIER\"", "\"TANK\"", "guaranteed_types[1]")]
        [InlineData("spawn.json", "\"max_area_m2\": 100.0", "\"max_area_m2\": \"big\"", "area_tiers[1].max_area_m2")]
        [InlineData("pickups.json", "\"guard_type\": \"SOLDIER\"", "\"guard_type\": \"soldier\"", "weapon_crate.guard_type")]
        [InlineData("pickups.json", "\"SNIPER_RIFLE\": 10", "\"SNIPER_RIFLE\": 1.5", "weapon_crate.loan_ammo.SNIPER_RIFLE")]
        public void A_wrong_type_names_the_file_and_the_key(string file, string find, string replace, string key)
        {
            BalanceConfigException e = Assert.Throws<BalanceConfigException>(() => LoadReplacing(file, find, replace));

            Assert.Equal(file, e.File);
            Assert.Equal(key, e.Key);
            Assert.Contains(file, e.Message, StringComparison.Ordinal);
            Assert.Contains("« " + key + " »", e.Message, StringComparison.Ordinal);
            Assert.Contains("attendu", e.Message, StringComparison.Ordinal);
        }

        private static string ReadReal(string name)
        {
            return File.ReadAllText(Path.Combine(BalanceSpecTests.BalanceDirectory, name));
        }

        private static BalanceConfig LoadWith(string file, string json)
        {
            return BalanceLoader.Load(name => name == file ? json : ReadReal(name));
        }

        private static BalanceConfig LoadReplacing(string file, string find, string replace)
        {
            string real = ReadReal(file);
            int at = real.IndexOf(find, StringComparison.Ordinal);
            Assert.True(at >= 0, $"« {find} » absent de {file}");
            return LoadWith(file, string.Concat(real.AsSpan(0, at), replace, real.AsSpan(at + find.Length)));
        }
    }
}
