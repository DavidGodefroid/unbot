using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, annexe A, « Progression et classements » : expérience = points marqués ;
    /// passer du niveau n au niveau n+1 demande 300 × n ; niveau maximal 30. Section 2, « Armes du
    /// joueur » : fusil d'assaut au niveau 3, fusil de précision au niveau 8.
    /// </summary>
    public class ProgressionTests
    {
        private static readonly BalanceConfig Config = PlayerHealthTests.Config;

        private readonly List<string> _events = new List<string>();

        private Progression NewProgression(long totalXp = 0)
        {
            var progression = new Progression(Config.Progression, Config.Weapons, totalXp);
            progression.LevelReached += level => _events.Add("niveau " + level);
            progression.WeaponUnlocked += weapon => _events.Add("arme " + weapon);
            return progression;
        }

        [Fact]
        public void Starts_at_level_1_with_the_pistol_only()
        {
            Progression progression = NewProgression();

            Assert.Equal(1, progression.Level);
            Assert.Equal(30, progression.MaxLevel);
            Assert.Equal(0L, progression.TotalXp);
            Assert.Equal(300L, progression.XpNextLevel);
            Assert.True(progression.IsUnlocked(WeaponId.Pistol));
            Assert.False(progression.IsUnlocked(WeaponId.AssaultRifle));
            Assert.False(progression.IsUnlocked(WeaponId.SniperRifle));
        }

        // Niveau n → n+1 : 300 × n, soit 300, 600, 900… ; cumulés : 300, 900, 1 800…
        [Theory]
        [InlineData(1, 0)]
        [InlineData(2, 300)]
        [InlineData(3, 900)]
        [InlineData(4, 1800)]
        [InlineData(5, 3000)]
        [InlineData(8, 8400)]
        [InlineData(30, 130500)]
        public void Cumulative_xp_thresholds_follow_300_times_n(int level, long totalXp)
        {
            Progression progression = NewProgression();

            Assert.Equal(totalXp, progression.TotalXpForLevel(level));
            Assert.Equal(level, NewProgression(totalXp).Level);
            if (level > 1)
            {
                Assert.Equal(level - 1, NewProgression(totalXp - 1).Level);
                Assert.Equal(300L * (level - 1), totalXp - progression.TotalXpForLevel(level - 1));
            }
        }

        [Fact]
        public void Xp_gained_equals_points_scored()
        {
            Progression progression = NewProgression();

            Assert.Equal(28L, progression.AddPoints(28));
            Assert.Equal(0L, progression.AddPoints(0));

            Assert.Equal(28L, progression.TotalXp);
            Assert.Equal(1, progression.Level);
            Assert.Empty(_events);
        }

        [Fact]
        public void Level_2_is_reached_at_exactly_300_xp()
        {
            Progression progression = NewProgression();

            progression.AddPoints(299);
            Assert.Equal(1, progression.Level);

            progression.AddPoints(1);
            Assert.Equal(2, progression.Level);
            Assert.Equal(900L, progression.XpNextLevel);
            Assert.Equal("niveau 2", string.Join(", ", _events));
        }

        [Fact]
        public void Assault_rifle_unlocks_at_level_3()
        {
            Progression progression = NewProgression(totalXp: 899);
            Assert.False(progression.IsUnlocked(WeaponId.AssaultRifle));

            progression.AddPoints(1);

            Assert.Equal(3, progression.Level);
            Assert.True(progression.IsUnlocked(WeaponId.AssaultRifle));
            Assert.False(progression.IsUnlocked(WeaponId.SniperRifle));
            Assert.Equal("niveau 3, arme AssaultRifle", string.Join(", ", _events));
        }

        [Fact]
        public void Sniper_rifle_unlocks_at_level_8()
        {
            Progression progression = NewProgression(totalXp: 8399);
            Assert.Equal(7, progression.Level);
            Assert.False(progression.IsUnlocked(WeaponId.SniperRifle));

            progression.AddPoints(1);

            Assert.Equal(8, progression.Level);
            Assert.True(progression.IsUnlocked(WeaponId.SniperRifle));
            Assert.Equal("niveau 8, arme SniperRifle", string.Join(", ", _events));
        }

        [Fact]
        public void Several_levels_can_be_gained_at_once()
        {
            Progression progression = NewProgression();

            progression.AddPoints(1800);

            Assert.Equal(4, progression.Level);
            Assert.Equal(3000L, progression.XpNextLevel);
            Assert.Equal("niveau 2, niveau 3, arme AssaultRifle, niveau 4", string.Join(", ", _events));
        }

        [Fact]
        public void Level_never_exceeds_30()
        {
            Progression progression = NewProgression(totalXp: 130499);
            Assert.Equal(29, progression.Level);

            progression.AddPoints(1);
            progression.AddPoints(1000000);

            Assert.Equal(30, progression.Level);
            Assert.Null(progression.XpNextLevel);
            Assert.Equal(1130500L, progression.TotalXp);
            Assert.Equal("niveau 30", string.Join(", ", _events));
            Assert.Equal(30, NewProgression(totalXp: 99999999).Level);
        }

        [Fact]
        public void Invalid_arguments_are_rejected()
        {
            Progression progression = NewProgression();

            Assert.Throws<ArgumentOutOfRangeException>(() => progression.AddPoints(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => progression.TotalXpForLevel(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => progression.TotalXpForLevel(31));
            Assert.Throws<ArgumentOutOfRangeException>(() => NewProgression(totalXp: -1));
            Assert.Throws<ArgumentNullException>(() => new Progression(null!, Config.Weapons));
            Assert.Throws<ArgumentNullException>(() => new Progression(Config.Progression, null!));
        }

        // Réglage de test : xp_per_point = 1,5 au lieu de 1,0. Arrondi au plus proche, demie vers le haut.
        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 2)] // 1,5
        [InlineData(10, 15)]
        [InlineData(25, 38)] // 37,5
        [InlineData(28, 42)]
        [InlineData(33, 50)] // 49,5
        [InlineData(300, 450)]
        public void Fractional_xp_per_point_is_rounded_half_up_in_integer_arithmetic(int points, long expectedXp)
        {
            BalanceConfig config = PlayerHealthTests.ConfigWith(
                BalanceLoader.ProgressionFile, "\"xp_per_point\": 1.0", "\"xp_per_point\": 1.5");
            var progression = new Progression(config.Progression, config.Weapons);

            Assert.Equal(expectedXp, progression.AddPoints(points));
            Assert.Equal(expectedXp, progression.TotalXp);
        }

        [Fact]
        public void Total_xp_saturates_instead_of_overflowing()
        {
            Progression progression = NewProgression(totalXp: long.MaxValue - 5);

            Assert.Equal(10L, progression.AddPoints(10));

            Assert.Equal(long.MaxValue, progression.TotalXp);
            Assert.Equal(30, progression.Level);
        }
    }
}
