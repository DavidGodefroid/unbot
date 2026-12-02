using System;
using System.Collections.Generic;
using System.IO;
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

        /// <summary>Vraie configuration, avec un seul texte remplacé dans un fichier (réglage de test).</summary>
        internal static BalanceConfig ConfigWith(string file, string oldText, string newText) =>
            BalanceLoader.Load(name =>
            {
                string text = File.ReadAllText(Path.Combine(BalanceSpecTests.BalanceDirectory, name));
                if (name != file)
                {
                    return text;
                }

                Assert.Contains(oldText, text, StringComparison.Ordinal);
                return text.Replace(oldText, newText, StringComparison.Ordinal);
            });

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
        }

        [Theory]
        [InlineData(-1f / 30f)]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        public void Invalid_step_durations_are_rejected(float dt)
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(80);

            Assert.Throws<ArgumentOutOfRangeException>(() => health.Tick(dt, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => health.Tick(dt, true, 1f, 40));
            Assert.Equal(20f, health.Health);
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

        // balance/pickups.json, medkit.heal_fraction : part de la vie maximale rendue par une trousse.
        [Theory]
        [InlineData(99, 0.5f, 51f)]
        [InlineData(20, 0.5f, 100f)]
        [InlineData(99, 0.25f, 26f)]
        [InlineData(99, 1f, 100f)]
        [InlineData(99, 3f, 100f)]
        public void Medkit_restores_the_configured_fraction_of_max_health_and_never_more_than_the_maximum(int damage, float fraction, float expected)
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(damage);

            Assert.True(health.Heal(fraction));

            Assert.Equal(expected, health.Health);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(-0.5f)]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        public void A_heal_fraction_that_is_not_positive_and_finite_is_rejected(float fraction)
        {
            PlayerHealth health = Solo();
            health.ApplyDamage(10);

            Assert.Throws<ArgumentOutOfRangeException>(() => health.Heal(fraction));
            Assert.Equal(90f, health.Health);
        }

        [Fact]
        public void Medkit_is_not_consumed_at_full_health()
        {
            PlayerHealth health = Solo();

            Assert.False(health.HealFull());

            health.ApplyDamage(1);
            Assert.True(health.HealFull());
            Assert.False(health.HealFull());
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
