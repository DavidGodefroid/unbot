using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, section 2 : « un robot détruit rapporte ses points, multipliés par la série en
    /// cours (+10 % par robot détruit sans mourir, plafond ×3) » ; « points de kill au tireur, bonus
    /// d'assistance de 30 % aux autres ». Valeurs de la spec en clair, vraie configuration.
    /// </summary>
    public class StreakScoreTests
    {
        private static readonly BalanceConfig Config = PlayerHealthTests.Config;

        private static StreakScore NewStreak(long best = 0) => new StreakScore(Config.Player, Config.Robots, best);

        private static StreakScore WithKills(int kills)
        {
            StreakScore streak = NewStreak();
            for (int i = 0; i < kills; i++)
            {
                streak.RegisterKill(RobotType.Scout);
            }

            return streak;
        }

        [Fact]
        public void New_streak_is_empty_with_multiplier_1()
        {
            StreakScore streak = NewStreak();

            Assert.Equal(0, streak.Kills);
            Assert.Equal(0L, streak.Score);
            Assert.Equal(0L, streak.BestScore);
            Assert.Equal(1.0f, streak.Multiplier);
        }

        [Theory]
        [InlineData(0, 1.0f)]
        [InlineData(1, 1.1f)]
        [InlineData(2, 1.2f)]
        [InlineData(3, 1.3f)]
        [InlineData(10, 2.0f)]
        [InlineData(19, 2.9f)]
        [InlineData(20, 3.0f)]
        [InlineData(21, 3.0f)]
        [InlineData(500, 3.0f)]
        public void Multiplier_gains_10_percent_per_robot_destroyed_and_caps_at_3(int robotsDestroyed, float expected)
        {
            Assert.Equal(expected, WithKills(robotsDestroyed).Multiplier);
        }

        [Theory]
        [InlineData(RobotType.Scout, 10)]
        [InlineData(RobotType.Soldier, 25)]
        [InlineData(RobotType.Brute, 60)]
        [InlineData(RobotType.Marksman, 100)]
        public void First_robot_of_a_streak_scores_its_points_times_1(RobotType type, int expected)
        {
            StreakScore streak = NewStreak();

            Assert.Equal(expected, streak.RegisterKill(type));
            Assert.Equal(1, streak.Kills);
            Assert.Equal(expected, streak.Score);
        }

        // Points × multiplicateur, arrondi au plus proche, la demie vers le haut.
        [Theory]
        [InlineData(1, RobotType.Scout, 11)] // 10 × 1,1
        [InlineData(1, RobotType.Soldier, 28)] // 25 × 1,1 = 27,5
        [InlineData(1, RobotType.Brute, 66)] // 60 × 1,1
        [InlineData(1, RobotType.Marksman, 110)] // 100 × 1,1
        [InlineData(2, RobotType.Soldier, 30)] // 25 × 1,2
        [InlineData(3, RobotType.Soldier, 33)] // 25 × 1,3 = 32,5
        [InlineData(7, RobotType.Brute, 102)] // 60 × 1,7
        [InlineData(19, RobotType.Soldier, 73)] // 25 × 2,9 = 72,5
        [InlineData(20, RobotType.Scout, 30)] // 10 × 3
        [InlineData(20, RobotType.Soldier, 75)] // 25 × 3
        [InlineData(20, RobotType.Brute, 180)] // 60 × 3
        [InlineData(20, RobotType.Marksman, 300)] // 100 × 3
        [InlineData(200, RobotType.Marksman, 300)] // jamais plus de ×3
        public void Points_are_multiplied_by_the_current_streak(int robotsAlreadyDestroyed, RobotType type, int expected)
        {
            StreakScore streak = WithKills(robotsAlreadyDestroyed);

            Assert.Equal(expected, streak.RegisterKill(type));
        }

        [Fact]
        public void Streak_score_adds_up_the_points_scored()
        {
            StreakScore streak = NewStreak();

            streak.RegisterKill(RobotType.Scout); // 10
            streak.RegisterKill(RobotType.Soldier); // 28
            streak.RegisterKill(RobotType.Brute); // 60 × 1,2 = 72
            streak.RegisterKill(RobotType.Marksman); // 100 × 1,3 = 130

            Assert.Equal(240L, streak.Score);
            Assert.Equal(240L, streak.BestScore);
            Assert.Equal(4, streak.Kills);
        }

        [Fact]
        public void Death_returns_the_streak_score_and_resets_the_streak()
        {
            StreakScore streak = NewStreak();
            var ended = new List<long>();
            streak.Ended += ended.Add;
            streak.RegisterKill(RobotType.Scout);
            streak.RegisterKill(RobotType.Soldier);

            Assert.Equal(38L, streak.End());

            Assert.Equal(38L, Assert.Single(ended));
            Assert.Equal(0, streak.Kills);
            Assert.Equal(0L, streak.Score);
            Assert.Equal(1.0f, streak.Multiplier);
            Assert.Equal(25, streak.RegisterKill(RobotType.Soldier));
        }

        [Fact]
        public void Best_streak_score_survives_death_and_only_grows()
        {
            StreakScore streak = NewStreak(best: 30);
            streak.RegisterKill(RobotType.Soldier);
            Assert.Equal(30L, streak.BestScore);

            streak.RegisterKill(RobotType.Soldier);
            Assert.Equal(53L, streak.BestScore);

            streak.End();
            streak.RegisterKill(RobotType.Scout);
            Assert.Equal(53L, streak.BestScore);
            Assert.Equal(0L, NewStreak().End());
        }

        [Theory]
        [InlineData(10, 3)]
        [InlineData(25, 8)] // 7,5
        [InlineData(28, 8)] // 8,4
        [InlineData(100, 30)]
        [InlineData(300, 90)]
        [InlineData(0, 0)]
        public void Assist_bonus_is_30_percent_of_the_shooter_points(int killPoints, int expected)
        {
            Assert.Equal(expected, NewStreak().AssistPoints(killPoints));
        }

        [Fact]
        public void Assist_counts_in_the_teammate_score_without_raising_its_multiplier()
        {
            StreakScore shooter = WithKills(1);
            StreakScore teammate = NewStreak();

            int points = shooter.RegisterKill(RobotType.Marksman); // 100 × 1,1 = 110

            Assert.Equal(33, teammate.RegisterAssist(points));
            Assert.Equal(33L, teammate.Score);
            Assert.Equal(33L, teammate.BestScore);
            Assert.Equal(0, teammate.Kills);
            Assert.Equal(1.0f, teammate.Multiplier);
        }

        // Annexe A : « Seules les rencontres en solo et en escouade validées par le serveur comptent. »
        [Fact]
        public void Unrecorded_points_are_shown_and_raise_the_multiplier_but_never_reach_the_best_score()
        {
            StreakScore streak = NewStreak(best: 15);

            Assert.Equal(10, streak.RegisterKill(RobotType.Scout, recorded: false));
            Assert.Equal(28, streak.RegisterKill(RobotType.Soldier, recorded: false));
            Assert.Equal(3, streak.RegisterAssist(10, recorded: false));

            Assert.Equal(41L, streak.Score);
            Assert.Equal(2, streak.Kills);
            Assert.Equal(1.2f, streak.Multiplier);
            Assert.Equal(0L, streak.RecordedScore);
            Assert.Equal(15L, streak.BestScore);

            // Un robot d'une rencontre créditée : ses points (10 × 1,2) sont les seuls enregistrés.
            Assert.Equal(12, streak.RegisterKill(RobotType.Scout));
            Assert.Equal(53L, streak.Score);
            Assert.Equal(12L, streak.RecordedScore);
            Assert.Equal(15L, streak.BestScore);

            Assert.Equal(53L, streak.End());
            Assert.Equal(12L, streak.LastEndedRecordedScore);
            Assert.Equal(0L, streak.RecordedScore);
            Assert.Equal(15L, streak.BestScore);
            Assert.Equal(1, streak.Generation);
        }

        [Fact]
        public void Unrecord_takes_refused_points_out_of_the_current_streak_or_of_the_one_that_just_ended()
        {
            StreakScore streak = NewStreak(best: 5);
            streak.RegisterKill(RobotType.Scout);
            streak.RegisterKill(RobotType.Scout);
            Assert.Equal(21L, streak.BestScore);

            // Série en cours : le score affiché reste, la part enregistrée et le meilleur score baissent.
            streak.Unrecord(0, 11);
            Assert.Equal(21L, streak.Score);
            Assert.Equal(10L, streak.RecordedScore);
            Assert.Equal(10L, streak.BestScore);

            // Série qui vient de finir : son score enregistré est corrigé, le meilleur score retombe à celui d'avant.
            streak.End();
            Assert.Equal(10L, streak.BestScore);
            streak.Unrecord(0, 10);
            Assert.Equal(0L, streak.LastEndedRecordedScore);
            Assert.Equal(5L, streak.BestScore);

            // Jamais sous zéro, et une série plus ancienne n'est pas corrigée.
            streak.RegisterKill(RobotType.Scout);
            streak.Unrecord(1, 50);
            Assert.Equal(0L, streak.RecordedScore);
            streak.End();
            streak.End();
            streak.Unrecord(0, 10);
            Assert.Equal(5L, streak.BestScore);
            Assert.Throws<ArgumentOutOfRangeException>(() => streak.Unrecord(3, -1));
        }

        [Fact]
        public void Invalid_arguments_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new StreakScore(null!, Config.Robots));
            Assert.Throws<ArgumentNullException>(() => new StreakScore(Config.Player, null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => NewStreak(best: -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => NewStreak().AssistPoints(-1));
        }

        [Fact]
        public void Points_saturate_instead_of_overflowing_with_an_absurd_rate()
        {
            // Réglage de test : assistance de 200 % au lieu de 30 %.
            BalanceConfig config = PlayerHealthTests.ConfigWith(
                BalanceLoader.PlayerFile, "\"assist_bonus\": 0.3", "\"assist_bonus\": 2.0");
            var streak = new StreakScore(config.Player, config.Robots);

            Assert.Equal(200, streak.AssistPoints(100));
            Assert.Equal(int.MaxValue, streak.AssistPoints(int.MaxValue));
            Assert.Equal(644245094, NewStreak().AssistPoints(int.MaxValue)); // 2 147 483 647 × 0,3 = 644 245 094,1
        }
    }
}
