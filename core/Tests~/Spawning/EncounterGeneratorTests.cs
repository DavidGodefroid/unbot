using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Annexe A, « Objets » (caisse d'arme), et section 5, « Solo » (groupes générés hors connexion).</summary>
    public class EncounterGeneratorTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static readonly WeaponId[] PistolOnly = { WeaponId.Pistol };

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
        public void Next_group_arrives_after_twenty_to_forty_seconds()
        {
            var random = new TestRandom(7);
            float min = float.MaxValue;
            float max = float.MinValue;
            for (int i = 0; i < 2000; i++)
            {
                float delay = EncounterGenerator.DrawNextGroupDelaySeconds(Config.Spawn, random);
                Assert.InRange(delay, 20f, 40f);
                min = Math.Min(min, delay);
                max = Math.Max(max, delay);
            }

            Assert.InRange(min, 20f, 21f);
            Assert.InRange(max, 39f, 40f);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            var random = new TestRandom(1);
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.DrawNextGroupDelaySeconds(null!, random));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.DrawNextGroupDelaySeconds(Config.Spawn, null!));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.RollWeaponCrate(null!, 1, PistolOnly, random));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.RollWeaponCrate(Config, 1, null!, random));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.RollWeaponCrate(Config, 1, PistolOnly, null!));
            Assert.Throws<ArgumentNullException>(() => EncounterGenerator.Generate(null!, 1, 50f, 1, 1, 0, 1, PistolOnly, random));
        }
    }
}
