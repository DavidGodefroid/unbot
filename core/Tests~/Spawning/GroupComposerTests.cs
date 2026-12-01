using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Annexe A : « Robots » (coût, niveau minimal), « Budget d'apparition », « Objets » (caisse d'arme).</summary>
    public class GroupComposerTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static readonly WeaponId[] PistolOnly = { WeaponId.Pistol };

        private static readonly Dictionary<RobotType, int> SpecCost = new Dictionary<RobotType, int>
        {
            [RobotType.Scout] = 1,
            [RobotType.Soldier] = 2,
            [RobotType.Brute] = 4,
            [RobotType.Marksman] = 4,
        };

        private static List<EncounterRobot> Compose(float area, int budget, int level, int threat, uint seed, bool guard = false)
        {
            var robots = new List<EncounterRobot>();
            GroupComposer.Compose(Config, SpawnBudget.TierFor(Config.Spawn, area), budget, level, threat, guard, new TestRandom(seed), robots);
            return robots;
        }

        private static bool AnyGroupHas(RobotType type, int level, int threat)
        {
            return Enumerable.Range(0, 1000).Any(seed => Compose(150f, 20, level, threat, (uint)seed).Any(r => r.Type == type));
        }

        [Fact]
        public void A_thousand_seeds_respect_every_rule()
        {
            float[] areas = { 12f, 50f, 150f };
            int[] minRobots = { 2, 4, 6 };
            int[] maxRobots = { 3, 6, 12 };
            for (uint seed = 0; seed < 1000; seed++)
            {
                int tier = (int)(seed % 3);
                int level = 1 + (int)(seed % 7);
                int threat = 1 + (int)(seed % 5);
                int budget = SpawnBudget.Compute(Config.Spawn, areas[tier], threat, level, (int)(seed % 11), 1 + (int)(seed % 4));

                List<EncounterRobot> robots = Compose(areas[tier], budget, level, threat, seed);

                int cost = robots.Sum(r => SpecCost[r.Type]);
                Assert.True(cost <= budget, $"graine {seed} : coût {cost} > budget {budget}");
                Assert.InRange(robots.Count, minRobots[tier], maxRobots[tier]);
                Assert.Contains(robots, r => r.Type == RobotType.Scout || r.Type == RobotType.Soldier);
                Assert.True(cost == budget || robots.Count == maxRobots[tier], $"graine {seed} : budget ou plafond non atteint");
                Assert.Equal(Enumerable.Range(1, robots.Count).Select(i => (uint)i), robots.Select(r => r.RobotId));
                Assert.True(level >= 2 || robots.All(r => r.Type != RobotType.Brute), $"graine {seed} : Brute au niveau 1");
                Assert.True(level >= 4 || threat >= 3 || robots.All(r => r.Type != RobotType.Marksman), $"graine {seed} : Tireur d'élite interdit");
            }
        }

        [Theory]
        [InlineData(RobotType.Brute, 1, 5, false)]
        [InlineData(RobotType.Brute, 2, 1, true)]
        [InlineData(RobotType.Marksman, 3, 2, false)]
        [InlineData(RobotType.Marksman, 4, 1, true)]
        [InlineData(RobotType.Marksman, 1, 3, true)]
        public void Types_follow_player_level_and_threat(RobotType type, int level, int threat, bool possible)
        {
            Assert.Equal(possible, AnyGroupHas(type, level, threat));
        }

        [Fact]
        public void Same_seed_gives_the_same_group_and_seeds_differ()
        {
            RobotType[] first = Compose(150f, 20, 5, 3, 42).Select(r => r.Type).ToArray();

            Assert.Equal(first, Compose(150f, 20, 5, 3, 42).Select(r => r.Type));
            Assert.Contains(Enumerable.Range(0, 20), seed => !first.SequenceEqual(Compose(150f, 20, 5, 3, (uint)seed).Select(r => r.Type)));
        }

        [Fact]
        public void Budget_wins_over_the_tier_minimum()
        {
            // Palier 20–100 m² : 4 robots au moins, mais un budget de 3 n'en paie que 3 au plus.
            for (uint seed = 0; seed < 200; seed++)
            {
                List<EncounterRobot> robots = Compose(50f, 3, 1, 1, seed);
                Assert.InRange(robots.Count, 2, 3);
                Assert.Equal(3, robots.Sum(r => SpecCost[r.Type]));
            }

            Assert.Empty(Compose(50f, 0, 1, 1, 1));
        }

        [Fact]
        public void A_weapon_crate_group_contains_a_soldier()
        {
            for (uint seed = 0; seed < 200; seed++)
            {
                Assert.Equal(RobotType.Soldier, Compose(12f, 3, 2, 1, seed, guard: true)[0].Type);
            }

            var robots = new List<EncounterRobot>();
            bool guarded = GroupComposer.Compose(Config, Config.Spawn.AreaTiers[0], 1, 2, 1, true, new TestRandom(1), robots);
            Assert.False(guarded);
            Assert.Equal(RobotType.Scout, Assert.Single(robots).Type);
        }

        [Fact]
        public void Weapon_crate_chance_is_ten_percent_from_level_two()
        {
            int crates = 0;
            for (uint seed = 0; seed < 20000; seed++)
            {
                Assert.Null(EncounterGenerator.RollWeaponCrate(Config, 1, PistolOnly, new TestRandom(seed)));
                WeaponId? weapon = EncounterGenerator.RollWeaponCrate(Config, 2, PistolOnly, new TestRandom(seed));
                crates += weapon.HasValue ? 1 : 0;
            }

            Assert.InRange(crates, 1800, 2200);
        }

        [Fact]
        public void Loaned_weapon_is_never_already_unlocked()
        {
            var seen = new HashSet<WeaponId>();
            WeaponId[] withRifle = { WeaponId.Pistol, WeaponId.AssaultRifle };
            WeaponId[] all = { WeaponId.Pistol, WeaponId.AssaultRifle, WeaponId.SniperRifle };
            for (uint seed = 0; seed < 5000; seed++)
            {
                WeaponId? fresh = EncounterGenerator.RollWeaponCrate(Config, 5, PistolOnly, new TestRandom(seed));
                if (fresh.HasValue)
                {
                    seen.Add(fresh.Value);
                }

                WeaponId? second = EncounterGenerator.RollWeaponCrate(Config, 5, withRifle, new TestRandom(seed));
                Assert.True(second == null || second == WeaponId.SniperRifle);
                Assert.Null(EncounterGenerator.RollWeaponCrate(Config, 30, all, new TestRandom(seed)));
            }

            Assert.Equal(new[] { WeaponId.AssaultRifle, WeaponId.SniperRifle }, seen.OrderBy(w => w));
        }

        [Fact]
        public void Offline_encounter_is_deterministic_and_guards_its_crate()
        {
            int crates = 0;
            for (uint seed = 0; seed < 2000; seed++)
            {
                Encounter a = EncounterGenerator.Generate(Config, seed, 50f, 2, 3, 2, 1, PistolOnly, new TestRandom(seed));
                Encounter b = EncounterGenerator.Generate(Config, seed, 50f, 2, 3, 2, 1, PistolOnly, new TestRandom(seed));

                Assert.Equal(a.Robots.Select(r => r.Type), b.Robots.Select(r => r.Type));
                Assert.Equal(string.Empty, a.EncounterId);
                Assert.Equal((ulong)seed, a.Seed);
                Assert.Equal(2, a.ThreatLevel);
                Assert.Equal(3, a.Wave);
                Assert.Equal(DateTimeOffset.MaxValue, a.ExpiresAt);
                Assert.InRange(a.Robots.Count, 4, 6);
                foreach (EncounterPickup crate in a.Pickups)
                {
                    crates++;
                    Assert.Equal(PickupType.WeaponCrate, crate.Type);
                    Assert.NotEqual(WeaponId.Pistol, crate.Weapon);
                    Assert.Contains(a.Robots, r => r.Type == RobotType.Soldier);
                }
            }

            Assert.InRange(crates, 150, 250);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            var robots = new List<EncounterRobot>();
            AreaTierConfig tier = Config.Spawn.AreaTiers[0];
            var random = new TestRandom(1);
            Assert.Throws<ArgumentNullException>(() => GroupComposer.IsAllowed(null!, 1, 1));
            Assert.Throws<ArgumentNullException>(() => GroupComposer.Compose(null!, tier, 3, 1, 1, false, random, robots));
            Assert.Throws<ArgumentNullException>(() => GroupComposer.Compose(Config, null!, 3, 1, 1, false, random, robots));
            Assert.Throws<ArgumentNullException>(() => GroupComposer.Compose(Config, tier, 3, 1, 1, false, null!, robots));
            Assert.Throws<ArgumentNullException>(() => GroupComposer.Compose(Config, tier, 3, 1, 1, false, random, null!));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.RollWeaponCrate(null!, 1, PistolOnly, random));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.RollWeaponCrate(Config, 1, null!, random));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.RollWeaponCrate(Config, 1, PistolOnly, null!));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.Generate(null!, 1, 50f, 1, 1, 0, 1, PistolOnly, random));
        }
    }
}
