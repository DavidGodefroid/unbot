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

        [Fact]
        public void Null_configuration_is_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new PlayerCombatState(null!, inSquad: false));
        }

        [Fact]
        public void Same_inputs_give_same_outputs()
        {
            static string Play()
            {
                var player = new PlayerCombatState(Config, inSquad: true);
                var log = new List<string>();
                player.StreakEnded += score => log.Add("fin " + score);
                player.Progression.LevelReached += level => log.Add("niveau " + level);
                for (int i = 0; i < 9000; i++)
                {
                    if (i % 13 == 0 && player.Health.CanPlay)
                    {
                        log.Add(player.RobotDestroyed((RobotType)(i % 4)).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }

                    if (i % 211 == 0)
                    {
                        player.Health.ApplyDamage(40);
                    }

                    player.Health.TickRevive(Step, i % 4000 < 2000 ? 1f : 9f, 30);
                    player.Health.Tick(Step, inCover: i % 2 == 0);
                }

                log.Add(player.Health.Status + " " + player.Health.Health + " " + player.Progression.TotalXp);
                return string.Join(";", log);
            }

            string first = Play();

            Assert.Contains("fin ", first);
            Assert.Contains("niveau 2", first);
            Assert.Equal(first, Play());
        }
    }
}
