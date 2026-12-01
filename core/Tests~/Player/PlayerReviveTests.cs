using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Core.Player;
using Xunit;

namespace Game.Core.Tests.Player
{
    /// <summary>
    /// docs/spec.md, section 2, « Vie, soin, mort » : mort en coop, à terre 45 s, relève après 3 s
    /// à moins de 2 m. La vie rendue par une relève n'est pas chiffrée par la spec : les tests la
    /// passent en paramètre (ici 40, valeur arbitraire de test).
    /// </summary>
    public class PlayerReviveTests
    {
        private const float Step = PlayerHealthTests.Step;
        private const int TestReviveHealth = 40;

        private readonly PlayerHealth _health = new PlayerHealth(PlayerHealthTests.Config.Player, inSquad: true);
        private readonly List<PlayerLifeEvent> _events = new List<PlayerLifeEvent>();

        public PlayerReviveTests()
        {
            _health.Changed += _events.Add;
            _health.ApplyDamage(100);
        }

        private bool Steps(int steps, float distanceMeters)
        {
            bool revived = false;
            for (int i = 0; i < steps; i++)
            {
                revived |= _health.Tick(Step, inCover: true, distanceMeters, TestReviveHealth);
            }

            return revived;
        }

        private bool Hold(float seconds, float distanceMeters) => Steps((int)MathF.Round(seconds * 30f), distanceMeters);

        [Fact]
        public void Squad_death_puts_the_player_down_for_45_seconds()
        {
            Assert.True(_health.InSquad);
            Assert.Equal(PlayerStatus.Downed, _health.Status);
            Assert.False(_health.CanPlay);
            Assert.Equal(0f, _health.Health);
            Assert.Equal(45f, _health.StatusSecondsRemaining);
            Assert.Equal(new[] { PlayerLifeEvent.Downed }, _events);
        }

        [Fact]
        public void Damage_and_medkit_are_ignored_while_downed()
        {
            _health.ApplyDamage(10);

            Assert.False(_health.HealFull());
            Assert.Equal(PlayerStatus.Downed, _health.Status);
            Assert.Equal(new[] { PlayerLifeEvent.Downed }, _events);
        }

        [Fact]
        public void Teammate_within_2_m_for_3_continuous_seconds_revives()
        {
            // 3 s à 30 Hz = 90 pas : pas encore relevé au pas 89, relevé au pas 90.
            Assert.False(Steps(89, distanceMeters: 1.9f));
            Assert.Equal(PlayerStatus.Downed, _health.Status);
            Assert.Equal(3f - Step, _health.ReviveProgressSeconds, 3);

            Assert.True(Steps(1, distanceMeters: 1.9f));
            Assert.Equal(PlayerStatus.Alive, _health.Status);
            Assert.Equal(TestReviveHealth, _health.HealthPoints);
            Assert.Equal(0f, _health.ReviveProgressSeconds);
            Assert.Equal(new[] { PlayerLifeEvent.Downed, PlayerLifeEvent.Revived }, _events);
        }

        [Fact]
        public void Revive_progress_resets_when_the_teammate_walks_away()
        {
            Assert.False(Hold(2.9f, distanceMeters: 1f));
            Assert.False(Steps(1, distanceMeters: 2.5f));
            Assert.Equal(0f, _health.ReviveProgressSeconds);

            Assert.False(Hold(2.9f, distanceMeters: 1f));
            Assert.Equal(PlayerStatus.Downed, _health.Status);

            Assert.True(Hold(0.1f, distanceMeters: 1f));
        }

        // « À moins de 2 m » : borne exclusive.
        [Theory]
        [InlineData(1.99f, true)]
        [InlineData(2.0f, false)]
        [InlineData(2.01f, false)]
        [InlineData(float.PositiveInfinity, false)]
        [InlineData(float.NaN, false)]
        public void Only_a_teammate_strictly_closer_than_2_m_revives(float distanceMeters, bool expected)
        {
            Assert.Equal(expected, Hold(10f, distanceMeters));

            Assert.Equal(expected ? PlayerStatus.Alive : PlayerStatus.Downed, _health.Status);
            Assert.Equal(0f, _health.ReviveProgressSeconds);
        }

        [Fact]
        public void Without_revive_the_solo_rule_applies_after_45_seconds()
        {
            // 45 s à 30 Hz = 1350 pas, puis 60 s de récupération = 1800 pas.
            Steps(1349, distanceMeters: 5f);
            Assert.Equal(PlayerStatus.Downed, _health.Status);

            Steps(1, distanceMeters: 5f);
            Assert.Equal(PlayerStatus.Recovering, _health.Status);
            Assert.Equal(60f, _health.StatusSecondsRemaining, 3);
            Assert.False(_health.Revive(TestReviveHealth));

            Assert.False(Steps(1799, distanceMeters: 1f));
            Assert.Equal(PlayerStatus.Recovering, _health.Status);

            Steps(1, distanceMeters: 1f);
            Assert.Equal(PlayerStatus.Alive, _health.Status);
            Assert.Equal(100f, _health.Health);
            Assert.Equal(new[] { PlayerLifeEvent.Downed, PlayerLifeEvent.Died, PlayerLifeEvent.Recovered }, _events);
        }

        [Fact]
        public void Revive_completing_on_the_very_step_the_45_seconds_expire_wins()
        {
            // Le coéquipier arrive au pas 1261 : ses 90 pas de maintien finissent au pas 1350, celui où
            // les 45 s expirent. La relève est évaluée avant les minuteries.
            Assert.False(Steps(1260, distanceMeters: 5f));
            Assert.False(Steps(89, distanceMeters: 1f));
            Assert.Equal(PlayerStatus.Downed, _health.Status);

            Assert.True(Steps(1, distanceMeters: 1f));

            Assert.Equal(PlayerStatus.Alive, _health.Status);
            Assert.Equal(TestReviveHealth, _health.HealthPoints);
            Assert.Equal(new[] { PlayerLifeEvent.Downed, PlayerLifeEvent.Revived }, _events);
        }

        [Fact]
        public void Revive_one_step_too_late_at_45_seconds_fails()
        {
            // Le coéquipier arrive au pas 1262 : il lui manque un pas de maintien quand les 45 s expirent.
            Assert.False(Steps(1261, distanceMeters: 5f));
            Assert.False(Steps(89, distanceMeters: 1f));

            Assert.Equal(PlayerStatus.Recovering, _health.Status);
            Assert.Equal(new[] { PlayerLifeEvent.Downed, PlayerLifeEvent.Died }, _events);
            Assert.False(Steps(200, distanceMeters: 1f));
        }

        [Fact]
        public void Server_decided_revive_is_immediate_and_validates_health()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _health.Revive(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => _health.Revive(101));

            Assert.True(_health.Revive(100));

            Assert.Equal(PlayerStatus.Alive, _health.Status);
            Assert.Equal(100f, _health.Health);
            Assert.False(_health.Revive(100));
        }

        [Fact]
        public void Regeneration_delay_restarts_after_a_revive()
        {
            Assert.True(_health.Revive(TestReviveHealth));

            PlayerHealthTests.Run(_health, 3.9f, inCover: true);
            Assert.Equal(40f, _health.Health, 3);

            PlayerHealthTests.Run(_health, 1.1f, inCover: true);
            Assert.Equal(45f, _health.Health, 3);
        }
    }
}
