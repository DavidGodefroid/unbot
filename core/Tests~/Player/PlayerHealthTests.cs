using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, section 2, « Vie, soin, mort » : vie, régénération, trousse, mort en solo.
    /// Les valeurs attendues sont celles de la spec, écrites en clair ; la configuration est la vraie.
    /// </summary>
    public class PlayerHealthTests
    {
        internal const float Step = 1f / 30f;

        internal static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        internal static void Run(PlayerHealth health, float seconds, bool inCover)
        {
            int steps = (int)MathF.Round(seconds * 30f);
            for (int i = 0; i < steps; i++)
            {
                health.Tick(Step, inCover);
            }
        }

        internal static PlayerHealth Solo() => new PlayerHealth(Config.Player, inSquad: false);

        [Fact]
        public void Starts_alive_with_100_health()
        {
            PlayerHealth health = Solo();

            Assert.Equal(100f, health.Health);
            Assert.Equal(100, health.HealthPoints);
            Assert.Equal(100, health.MaxHealth);
            Assert.Equal(PlayerStatus.Alive, health.Status);
            Assert.True(health.CanPlay);
        }

        [Fact]
        public void Damage_removes_health()
        {
            PlayerHealth health = Solo();

            health.ApplyDamage(30);
            health.ApplyDamage(0);

            Assert.Equal(70f, health.Health);
            Assert.Throws<ArgumentOutOfRangeException>(() => health.ApplyDamage(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => health.Tick(-Step, true));
        }

        [Fact]
        public void No_regeneration_before_4_seconds_without_damage()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);

            Run(health, 3.9f, inCover: true);

            Assert.Equal(20f, health.Health);
        }

        [Fact]
        public void No_regeneration_out_of_cover()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);

            Run(health, 30f, inCover: false);

            Assert.Equal(20f, health.Health);
        }

        [Fact]
        public void Regenerates_5_per_second_after_the_delay_without_drift_at_30_hz()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);

            Run(health, 4f, inCover: true);
            Assert.Equal(20f, health.Health, 3);

            Run(health, 2f, inCover: true);
            Assert.Equal(30f, health.Health, 3);
            Assert.Equal(30, health.HealthPoints);

            Run(health, 1f, inCover: true);
            Assert.Equal(35f, health.Health, 3);
        }

        [Fact]
        public void Delay_runs_out_of_cover_and_regeneration_starts_once_in_cover()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);

            Run(health, 10f, inCover: false);
            Run(health, 1f, inCover: true);

            Assert.Equal(25f, health.Health, 3);
        }

        [Fact]
        public void Regeneration_stops_at_50()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);

            Run(health, 4f + 60f, inCover: true);

            Assert.Equal(50f, health.Health);
        }

        [Fact]
        public void Health_above_50_never_regenerates_nor_drops()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(40);

            Run(health, 60f, inCover: true);

            Assert.Equal(60f, health.Health);
        }

        [Fact]
        public void Damage_restarts_the_4_second_delay()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);
            Run(health, 5f, inCover: true);
            Assert.Equal(25f, health.Health, 3);

            health.ApplyDamage(5);
            Run(health, 3.9f, inCover: true);
            Assert.Equal(20f, health.Health, 3);

            Run(health, 1.1f, inCover: true);
            Assert.Equal(25f, health.Health, 3);
        }

        [Fact]
        public void Medkit_restores_full_health()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(99);

            Assert.True(health.HealFull());

            Assert.Equal(100f, health.Health);
        }

        [Fact]
        public void Solo_death_recovers_for_60_seconds_then_returns_alive_at_100()
        {
            PlayerHealth health = Solo();
            var events = new List<PlayerLifeEvent>();
            health.Changed += events.Add;

            health.ApplyDamage(45);
            health.ApplyDamage(55);

            Assert.Equal(PlayerStatus.Recovering, health.Status);
            Assert.False(health.CanPlay);
            Assert.Equal(0, health.HealthPoints);
            Assert.Equal(60f, health.StatusSecondsRemaining);
            Assert.Equal(new[] { PlayerLifeEvent.Died }, events);

            // 60 s à 30 Hz = 1800 pas : encore en récupération au pas 1799, en vie au pas 1800.
            Run(health, 60f - Step, inCover: true);
            Assert.Equal(PlayerStatus.Recovering, health.Status);

            health.Tick(Step, inCover: true);
            Assert.Equal(PlayerStatus.Alive, health.Status);
            Assert.Equal(100f, health.Health);
            Assert.Equal(0f, health.StatusSecondsRemaining);
            Assert.Equal(new[] { PlayerLifeEvent.Died, PlayerLifeEvent.Recovered }, events);
        }

        [Fact]
        public void Damage_and_medkit_are_ignored_while_recovering()
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(500);

            health.ApplyDamage(10);
            Assert.False(health.HealFull());
            Run(health, 30f, inCover: true);

            Assert.Equal(PlayerStatus.Recovering, health.Status);
            Assert.Equal(0f, health.Health);
            Assert.Equal(30f, health.StatusSecondsRemaining, 2);
        }
    }
}
