using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// Indépendance au découpage en pas : à 15, 30 ou 60 Hz, les mêmes durées de la spec donnent le
    /// même résultat, à un pas près pour les changements d'état. Un pas plus long que le temps restant
    /// d'une minuterie reporte le reliquat sur l'état suivant.
    /// </summary>
    public class PlayerStepRateTests
    {
        private const int TestReviveHealth = 40;

        private static PlayerHealth NewHealth(bool inSquad) => new PlayerHealth(PlayerHealthTests.Config.Player, inSquad);

        private static void Steps(PlayerHealth health, int hz, int steps, bool inCover, float distanceMeters = float.PositiveInfinity)
        {
            for (int i = 0; i < steps; i++)
            {
                health.Tick(1f / hz, inCover, distanceMeters, TestReviveHealth);
            }
        }

        [Theory]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(60)]
        public void Regeneration_is_the_same_at_any_step_rate(int hz)
        {
            PlayerHealth health = NewHealth(inSquad: false);
            health.ApplyDamage(80);

            Steps(health, hz, 4 * hz, inCover: true);
            Assert.Equal(20f, health.Health, 2);

            Steps(health, hz, 2 * hz, inCover: true);
            Assert.Equal(30f, health.Health, 2); // 4 s de délai puis 2 s à 5 PV/s

            Steps(health, hz, 3 * hz, inCover: false);
            Steps(health, hz, 1 * hz, inCover: true);
            Assert.Equal(35f, health.Health, 2);

            Steps(health, hz, 30 * hz, inCover: true);
            Assert.Equal(50f, health.Health);
        }

        [Theory]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(60)]
        public void Solo_recovery_lasts_60_seconds_at_any_step_rate(int hz)
        {
            PlayerHealth health = NewHealth(inSquad: false);
            health.ApplyDamage(100);

            Steps(health, hz, (60 * hz) - 1, inCover: false);
            Assert.Equal(PlayerStatus.Recovering, health.Status);

            Steps(health, hz, 2, inCover: false);
            Assert.Equal(PlayerStatus.Alive, health.Status);
            Assert.Equal(100f, health.Health);
        }

        [Theory]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(60)]
        public void Downed_lasts_45_seconds_at_any_step_rate(int hz)
        {
            PlayerHealth health = NewHealth(inSquad: true);
            health.ApplyDamage(100);

            Steps(health, hz, (45 * hz) - 1, inCover: false);
            Assert.Equal(PlayerStatus.Downed, health.Status);

            Steps(health, hz, 2, inCover: false);
            Assert.Equal(PlayerStatus.Recovering, health.Status);
            Assert.Equal(60f, health.StatusSecondsRemaining, 0);
        }

        [Theory]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(60)]
        public void Revive_takes_3_seconds_at_any_step_rate(int hz)
        {
            PlayerHealth health = NewHealth(inSquad: true);
            health.ApplyDamage(100);

            Steps(health, hz, (3 * hz) - 1, inCover: false, distanceMeters: 1f);
            Assert.Equal(PlayerStatus.Downed, health.Status);

            Steps(health, hz, 2, inCover: false, distanceMeters: 1f);
            Assert.Equal(PlayerStatus.Alive, health.Status);
            Assert.Equal(TestReviveHealth, health.HealthPoints);
        }

        [Fact]
        public void A_step_longer_than_the_downed_time_carries_the_rest_into_recovery()
        {
            PlayerHealth health = NewHealth(inSquad: true);
            health.ApplyDamage(100);

            health.Tick(50f, inCover: false); // 45 s à terre, puis 5 s de récupération

            Assert.Equal(PlayerStatus.Recovering, health.Status);
            Assert.Equal(55f, health.StatusSecondsRemaining, 3);

            health.Tick(55f, inCover: false);
            Assert.Equal(PlayerStatus.Alive, health.Status);
            Assert.Equal(100f, health.Health);
        }

        [Fact]
        public void A_single_long_step_goes_through_downed_recovery_and_back_to_regeneration()
        {
            PlayerHealth health = NewHealth(inSquad: true);
            health.ApplyDamage(100);

            health.Tick(45f + 60f + 3f, inCover: true); // de retour en vie depuis 3 s
            Assert.Equal(PlayerStatus.Alive, health.Status);

            health.ApplyDamage(90);
            health.Tick(3f, inCover: true);
            Assert.Equal(10f, health.Health); // le délai de 4 s repart du dégât

            health.Tick(3f, inCover: true);
            Assert.Equal(20f, health.Health, 3); // 6 s après le dégât : 2 s à 5 PV/s
        }
    }
}
