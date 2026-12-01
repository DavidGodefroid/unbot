using System.Collections.Generic;
using System.Globalization;
using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, section 4, « États de l'application » : la pause gèle le combat, pas les
    /// minuteries « à terre » et « récupération ». Et déterminisme de <see cref="PlayerHealth"/>.
    /// </summary>
    public class PlayerPauseTests
    {
        private const float Step = PlayerHealthTests.Step;

        [Fact]
        public void Pause_freezes_damage_heal_and_regeneration_while_alive()
        {
            PlayerHealth health = PlayerHealthTests.Solo();
            health.ApplyDamage(80);
            PlayerHealthTests.Run(health, 5f, inCover: true);

            health.SetPaused(true);
            Assert.Equal(PlayerStatus.Paused, health.Status);
            health.ApplyDamage(10);
            Assert.False(health.HealFull());
            PlayerHealthTests.Run(health, 5f, inCover: true);
            Assert.Equal(25f, health.Health, 3);

            health.SetPaused(false);
            PlayerHealthTests.Run(health, 1f, inCover: true);
            Assert.Equal(PlayerStatus.Alive, health.Status);
            Assert.Equal(30f, health.Health, 3);
        }

        [Fact]
        public void Pause_does_not_stop_the_recovery_timer()
        {
            PlayerHealth health = PlayerHealthTests.Solo();
            health.ApplyDamage(100);
            health.SetPaused(true);

            Assert.Equal(PlayerStatus.Recovering, health.Status);
            PlayerHealthTests.Run(health, 60f, inCover: false);

            Assert.Equal(PlayerStatus.Paused, health.Status);
            Assert.Equal(100f, health.Health);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Same_inputs_give_same_outputs(bool inSquad)
        {
            string Play()
            {
                var health = new PlayerHealth(PlayerHealthTests.Config.Player, inSquad);
                var log = new List<string>();
                health.Changed += e => log.Add(e.ToString());
                for (int i = 0; i < 6000; i++)
                {
                    if (i % 97 == 0)
                    {
                        health.ApplyDamage(23);
                    }

                    health.TickRevive(Step, i % 400 < 80 ? 1f : 3f, 35);
                    health.Tick(Step, inCover: i % 5 != 0);
                    log.Add(health.Health.ToString("R", CultureInfo.InvariantCulture));
                }

                return string.Join(";", log);
            }

            string first = Play();

            Assert.Contains(inSquad ? "Downed" : "Died", first);
            Assert.Equal(first, Play());
        }
    }
}
