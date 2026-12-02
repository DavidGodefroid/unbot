using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, section 2, « Vie, soin, mort » : « Mort en solo : la série retombe à zéro, score
    /// de la série enregistré, 60 s de récupération avant de rejouer. L'expérience et les armes
    /// débloquées sont conservées. » ; « Mort en coop : […] Sans relève, même règle qu'en solo. »
    /// </summary>
    public class PlayerCombatStateTests
    {
        private const float Step = PlayerHealthTests.Step;

        private static readonly BalanceConfig Config = PlayerHealthTests.Config;

        private readonly List<long> _streaksEnded = new List<long>();
        private int _lentWeaponsLost;

        private PlayerCombatState NewPlayer(bool inSquad, long totalXp = 0, long bestStreakScore = 0)
        {
            var player = new PlayerCombatState(Config, inSquad, totalXp, bestStreakScore);
            player.StreakEnded += _streaksEnded.Add;
            player.LentWeaponsLost += () => _lentWeaponsLost++;
            return player;
        }

        [Fact]
        public void Robot_points_feed_the_streak_and_the_experience()
        {
            PlayerCombatState player = NewPlayer(inSquad: false);

            Assert.Equal(10, player.RobotDestroyed(RobotType.Scout));
            Assert.Equal(28, player.RobotDestroyed(RobotType.Soldier)); // 25 × 1,1 = 27,5

            Assert.Equal(38L, player.Streak.Score);
            Assert.Equal(38L, player.Progression.TotalXp);
        }

        [Fact]
        public void Solo_death_resets_the_streak_returns_its_score_and_keeps_xp_and_unlocked_weapons()
        {
            PlayerCombatState player = NewPlayer(inSquad: false, totalXp: 900);
            player.RobotDestroyed(RobotType.Marksman); // 100
            player.RobotDestroyed(RobotType.Marksman); // 110

            player.Health.ApplyDamage(100);

            Assert.Equal(PlayerStatus.Recovering, player.Health.Status);
            Assert.Equal(210L, Assert.Single(_streaksEnded));
            Assert.Equal(1, _lentWeaponsLost);
            Assert.Equal(0, player.Streak.Kills);
            Assert.Equal(0L, player.Streak.Score);
            Assert.Equal(1.0f, player.Streak.Multiplier);
            Assert.Equal(210L, player.Streak.BestScore);
            Assert.Equal(1110L, player.Progression.TotalXp);
            Assert.Equal(3, player.Progression.Level);
            Assert.True(player.Progression.IsUnlocked(WeaponId.AssaultRifle));

            PlayerHealthTests.Run(player.Health, 60f, inCover: false);
            Assert.Equal(PlayerStatus.Alive, player.Health.Status);
            Assert.Equal(100f, player.Health.Health);
            Assert.Equal(10, player.RobotDestroyed(RobotType.Scout));
            Assert.Single(_streaksEnded);
        }

        [Fact]
        public void Downed_then_revived_keeps_the_streak()
        {
            PlayerCombatState player = NewPlayer(inSquad: true);
            player.RobotDestroyed(RobotType.Scout);

            player.Health.ApplyDamage(100);
            Assert.Equal(PlayerStatus.Downed, player.Health.Status);
            Assert.True(player.Health.Revive(100));

            Assert.Empty(_streaksEnded);
            Assert.Equal(0, _lentWeaponsLost);
            Assert.Equal(11, player.RobotDestroyed(RobotType.Scout)); // 10 × 1,1
        }

        [Fact]
        public void Downed_without_revive_applies_the_solo_rule_after_45_seconds()
        {
            PlayerCombatState player = NewPlayer(inSquad: true, bestStreakScore: 500);
            player.RobotDestroyed(RobotType.Brute); // 60
            player.Health.ApplyDamage(100);

            PlayerHealthTests.Run(player.Health, 45f - Step, inCover: false);
            Assert.Empty(_streaksEnded);

            player.Health.Tick(Step, inCover: false);

            Assert.Equal(PlayerStatus.Recovering, player.Health.Status);
            Assert.Equal(60L, Assert.Single(_streaksEnded));
            Assert.Equal(1, _lentWeaponsLost);
            Assert.Equal(0L, player.Streak.Score);
            Assert.Equal(500L, player.Streak.BestScore);
            Assert.Equal(60L, player.Progression.TotalXp);
        }

        [Fact]
        public void Assist_gives_30_percent_of_the_shooter_points_as_score_and_experience()
        {
            PlayerCombatState shooter = NewPlayer(inSquad: true);
            PlayerCombatState teammate = NewPlayer(inSquad: true);

            int points = shooter.RobotDestroyed(RobotType.Marksman); // 100

            Assert.Equal(30, teammate.TeammateDestroyedRobot(points));
            Assert.Equal(30L, teammate.Streak.Score);
            Assert.Equal(30L, teammate.Progression.TotalXp);
            Assert.Equal(1.0f, teammate.Streak.Multiplier);
        }

        // Section 5 : hors connexion, « sans score ni progression ».
        [Fact]
        public void An_uncredited_encounter_shows_its_points_but_gives_no_experience_and_no_recorded_score()
        {
            PlayerCombatState player = NewPlayer(inSquad: true);

            Assert.Equal(10, player.RobotDestroyed(RobotType.Scout, credited: false));
            Assert.Equal(8, player.TeammateDestroyedRobot(25, credited: false));

            Assert.Equal(18L, player.Streak.Score);
            Assert.Equal(1.1f, player.Streak.Multiplier);
            Assert.Equal(0L, player.Streak.RecordedScore);
            Assert.Equal(0L, player.Streak.BestScore);
            Assert.Equal(0L, player.Progression.TotalXp);

            // La même chose dans une rencontre créditée : 10 × 1,1 = 11 points, et 8 d'assistance.
            Assert.Equal(11, player.RobotDestroyed(RobotType.Scout));
            Assert.Equal(8, player.TeammateDestroyedRobot(25));
            Assert.Equal(37L, player.Streak.Score);
            Assert.Equal(19L, player.Streak.RecordedScore);
            Assert.Equal(19L, player.Progression.TotalXp);
        }

        [Fact]
        public void Null_configuration_is_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new PlayerCombatState(null!, inSquad: false));
        }

        // Sans abonné à StreakEnded, la série est quand même remise à zéro à la mort.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Death_resets_the_streak_even_without_any_subscriber(bool inSquad)
        {
            var player = new PlayerCombatState(Config, inSquad);
            player.RobotDestroyed(RobotType.Scout); // 10
            player.RobotDestroyed(RobotType.Soldier); // 28

            player.Health.ApplyDamage(100);
            PlayerHealthTests.Run(player.Health, 45f, inCover: false);

            Assert.Equal(PlayerStatus.Recovering, player.Health.Status);
            Assert.Equal(0, player.Streak.Kills);
            Assert.Equal(0L, player.Streak.Score);
            Assert.Equal(1.0f, player.Streak.Multiplier);
            Assert.Equal(38L, player.Streak.BestScore);
            Assert.Equal(38L, player.Progression.TotalXp);
        }

        [Theory]
        [InlineData(PlayerStatus.Downed)]
        [InlineData(PlayerStatus.Recovering)]
        [InlineData(PlayerStatus.Paused)]
        public void A_player_who_cannot_play_scores_neither_points_nor_assist(PlayerStatus status)
        {
            PlayerCombatState player = NewPlayer(inSquad: status == PlayerStatus.Downed);
            player.RobotDestroyed(RobotType.Scout); // 10
            if (status == PlayerStatus.Paused)
            {
                player.Health.SetPaused(true);
            }
            else
            {
                player.Health.ApplyDamage(100);
            }

            Assert.Equal(status, player.Health.Status);
            long scoreBefore = player.Streak.Score;
            int killsBefore = player.Streak.Kills;

            Assert.Equal(0, player.RobotDestroyed(RobotType.Marksman));
            Assert.Equal(0, player.TeammateDestroyedRobot(100));

            Assert.Equal(scoreBefore, player.Streak.Score);
            Assert.Equal(killsBefore, player.Streak.Kills);
            Assert.Equal(10L, player.Streak.BestScore);
            Assert.Equal(10L, player.Progression.TotalXp);
        }

        [Theory]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(60)]
        public void Squad_death_scenario_is_the_same_at_any_step_rate(int hz)
        {
            PlayerCombatState player = NewPlayer(inSquad: true);
            void Steps(int steps, float distanceMeters)
            {
                for (int i = 0; i < steps; i++)
                {
                    player.Health.Tick(1f / hz, inCover: false, distanceMeters, 40);
                }
            }

            player.RobotDestroyed(RobotType.Scout); // 10
            player.Health.ApplyDamage(100);
            Steps(3 * hz, distanceMeters: 1f); // relevé au bout de 3 s
            Assert.Equal(PlayerStatus.Alive, player.Health.Status);
            Assert.Equal(11, player.RobotDestroyed(RobotType.Scout)); // série conservée : 10 × 1,1

            player.Health.ApplyDamage(40);
            Assert.Equal(PlayerStatus.Downed, player.Health.Status);
            Steps((45 * hz) - 1, distanceMeters: 5f);
            Assert.Empty(_streaksEnded);

            Steps(2, distanceMeters: 5f);
            Assert.Equal(PlayerStatus.Recovering, player.Health.Status);
            Assert.Equal(21L, Assert.Single(_streaksEnded));
            Assert.Equal(0, player.RobotDestroyed(RobotType.Scout));

            Steps(60 * hz, distanceMeters: 5f);
            Assert.Equal(PlayerStatus.Alive, player.Health.Status);
            Assert.Equal(10, player.RobotDestroyed(RobotType.Scout));
            Assert.Equal(31L, player.Progression.TotalXp);
        }
    }
}
