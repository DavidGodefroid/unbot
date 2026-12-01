using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, section 4, « États de l'application » : la pause gèle le combat, pas les
    /// minuteries « à terre » et « récupération ».
    /// </summary>
    public class PlayerPauseTests
    {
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

        [Fact]
        public void Pause_does_not_stop_the_downed_timer()
        {
            var health = new PlayerHealth(PlayerHealthTests.Config.Player, inSquad: true);
            health.ApplyDamage(100);
            health.SetPaused(true);

            Assert.Equal(PlayerStatus.Downed, health.Status);
            PlayerHealthTests.Run(health, 45f, inCover: false);

            Assert.Equal(PlayerStatus.Recovering, health.Status);
        }
    }
}
