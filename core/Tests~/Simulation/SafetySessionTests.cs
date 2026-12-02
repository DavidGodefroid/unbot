using System;
using System.IO;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Règles de la section 7 vues par l'API publique <see cref="SafetySession"/> : pause à
    /// 15 km/h pendant 3 s, suivi perdu, lumière faible, reprise manuelle, hystérésis d'une seconde,
    /// pause du joueur, rappel après 30 minutes de jeu continu.</summary>
    public class SafetySessionTests
    {
        private const float Dt = 1f / 30f;

        private static readonly SafetyConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).Safety;

        private readonly FakePlayerPose _pose = new FakePlayerPose(new Vector3(0f, 1.6f, 0f));
        private readonly SafetySession _safety = new SafetySession(Config);

        private static Vector3 Kmh(float kmh) => new Vector3(kmh / 3.6f, 0f, 0f);

        private SafetyEvents Run(int steps, bool resume = false)
        {
            SafetyEvents seen = SafetyEvents.None;
            for (int n = 0; n < steps; n++)
            {
                seen |= _safety.Update(_pose, Dt, resume && n == 0);
            }

            return seen;
        }

        private int StepsUntilPaused(int max)
        {
            for (int n = 1; n <= max; n++)
            {
                if ((_safety.Update(_pose, Dt, false) & SafetyEvents.Paused) != 0)
                {
                    return n;
                }
            }

            return -1;
        }

        [Fact]
        public void Spec_values()
        {
            Assert.Equal(15f, Config.SpeedPauseKmh);
            Assert.Equal(3f, Config.SpeedPauseDurationSeconds);
            Assert.Equal(30, Config.BreakReminderMinutes);
            Assert.Equal(1f, SafetySession.ResumeSettleSeconds);
        }

        [Fact]
        public void Above_15_kmh_for_3_seconds_pauses_and_exactly_15_never_does()
        {
            _pose.Velocity = Kmh(15f) * 0.9999f;
            Assert.Equal(-1, StepsUntilPaused(600));

            _pose.Velocity = Kmh(16f);
            Assert.Equal(90, StepsUntilPaused(200));
            Assert.True(_safety.IsPaused);
            Assert.True(_safety.IsSafetyPaused);
            Assert.Equal(PauseReason.Speed, _safety.Reason);
        }

        [Theory]
        [InlineData(false, true, PauseReason.TrackingLost)]
        [InlineData(true, false, PauseReason.LowLight)]
        public void Lost_tracking_or_low_light_pauses_at_once_and_blocks_the_resume(bool tracking, bool light, PauseReason reason)
        {
            _pose.IsTracking = tracking;
            _pose.IsLightSufficient = light;

            Assert.Equal(SafetyEvents.Paused, _safety.Update(_pose, Dt, false));
            Assert.Equal(reason, _safety.Reason);
            Assert.False(_safety.CanResume);
            Assert.Equal(SafetyEvents.None, Run(30, resume: true));
            Assert.True(_safety.IsPaused);
        }

        [Fact]
        public void Resume_is_manual_only()
        {
            _pose.IsTracking = false;
            Run(1);
            _pose.IsTracking = true;

            Assert.Equal(SafetyEvents.None, Run(300));
            Assert.True(_safety.CanResume);
            Assert.Equal(PauseReason.TrackingLost, _safety.Reason);
            Assert.Equal(SafetyEvents.Resumed, _safety.Update(_pose, Dt, true));
            Assert.False(_safety.IsPaused);
            Assert.Equal(PauseReason.None, _safety.Reason);
        }

        [Fact]
        public void Resume_is_impossible_while_riding_and_waits_one_second_below_the_threshold()
        {
            _pose.Velocity = Kmh(20f);
            StepsUntilPaused(200);

            Assert.False(_safety.CanResume);
            Assert.True(_safety.StillFast);
            Assert.Equal(SafetyEvents.None, Run(1, resume: true));
            Assert.True(_safety.IsPaused);

            _pose.Velocity = Vector3.Zero;
            Run(28);
            Assert.Equal(SafetyEvents.None, Run(1, resume: true));
            Assert.False(_safety.CanResume, "29 pas sous le seuil");
            Run(1);
            Assert.True(_safety.CanResume, "30 pas, une seconde, sous le seuil");
            Assert.False(_safety.StillFast);
            Assert.Equal(SafetyEvents.Resumed, _safety.Update(_pose, Dt, true));
        }

        [Fact]
        public void A_speed_pause_lifted_into_a_tracking_loss_while_riding_cannot_be_resumed()
        {
            // Relecture de #15 : la pause de vitesse passe en « suivi perdu » pendant une coupure ;
            // au retour du suivi, toujours en roulant, la raison redevient la vitesse et rien ne reprend.
            _pose.Velocity = Kmh(21.6f);
            Assert.Equal(90, StepsUntilPaused(200));
            _pose.IsTracking = false;
            Run(15, resume: true);
            Assert.Equal(PauseReason.TrackingLost, _safety.Reason);

            _pose.IsTracking = true;
            Assert.Equal(SafetyEvents.None, Run(30, resume: true));
            Assert.Equal(PauseReason.Speed, _safety.Reason);
            Assert.False(_safety.CanResume);
        }

        [Fact]
        public void A_tracking_loss_while_riding_does_not_open_the_resume()
        {
            _pose.Velocity = Kmh(21.6f);
            _pose.IsTracking = false;
            Run(1);
            _pose.IsTracking = true;

            Assert.Equal(SafetyEvents.None, Run(10, resume: true));
            Assert.Equal(PauseReason.TrackingLost, _safety.Reason);
            Assert.True(_safety.StillFast);
        }

        [Fact]
        public void Player_pause_stops_play_time_and_is_lifted_by_resume_or_the_pause_button()
        {
            Run(30);
            _safety.TogglePause();
            Assert.True(_safety.IsPaused);
            Assert.False(_safety.IsSafetyPaused);
            Assert.Equal(PauseReason.None, _safety.Reason);
            float left = _safety.BreakReminderSecondsLeft;

            _pose.IsTracking = false;
            Assert.Equal(SafetyEvents.None, Run(300));
            Assert.Equal(1.0, _safety.PlaySeconds, 3);
            Assert.Equal(left, _safety.BreakReminderSecondsLeft);
            Assert.Equal(SafetyEvents.None, Run(1, resume: true));
            Assert.True(_safety.UserPaused, "suivi perdu : « Reprendre » attend");

            _pose.IsTracking = true;
            Run(1, resume: true);
            Assert.False(_safety.IsPaused);

            _safety.Suspend();
            _safety.Suspend();
            Assert.True(_safety.UserPaused);
            _safety.TogglePause();
            Assert.False(_safety.IsPaused);
        }

        [Fact]
        public void Player_pause_while_riding_resumes_after_one_second_counted_during_the_pause()
        {
            _pose.Velocity = Kmh(20f);
            Run(10);
            _safety.Suspend();
            Assert.Equal(SafetyEvents.None, Run(1, resume: true));
            Assert.True(_safety.UserPaused);

            _pose.Velocity = Vector3.Zero;
            Run(30);
            Run(1, resume: true);
            Assert.False(_safety.IsPaused);
        }

        [Fact]
        public void Break_reminder_after_every_30_minutes_of_play_pauses_excluded()
        {
            Assert.Equal(1800f, _safety.BreakReminderSecondsLeft);
            Run(1000);
            _pose.IsLightSufficient = false;
            Run(500);
            _pose.IsLightSufficient = true;
            Assert.Equal(1800f - 1000f / 30f, _safety.BreakReminderSecondsLeft, 2);
            Run(1, resume: true);
            _safety.TogglePause();
            Run(500);
            _safety.TogglePause();

            Assert.Equal(SafetyEvents.None, Run(53999 - 1000));
            Assert.Equal(SafetyEvents.BreakReminder, _safety.Update(_pose, Dt, false));
            Assert.Equal(30, _safety.BreakReminderMinutes);
            Assert.Equal(1800f, _safety.BreakReminderSecondsLeft, 2);
            Assert.Equal(SafetyEvents.None, Run(53999));
            Assert.Equal(SafetyEvents.BreakReminder, Run(1));
            Assert.Equal(60, _safety.BreakReminderMinutes);
        }

        [Fact]
        public void Break_reminder_with_variable_frame_times()
        {
            for (int n = 0; n < 1800 * 60 - 1; n++)
            {
                Assert.Equal(SafetyEvents.None, _safety.Update(_pose, 1f / 60f, false));
            }

            Assert.Equal(SafetyEvents.BreakReminder, _safety.Update(_pose, 1f / 60f, false));
            Assert.Equal(SafetyEvents.None, _safety.Update(_pose, float.NaN, false) | _safety.Update(_pose, -1f, false));
            Assert.Equal(1800.0, _safety.PlaySeconds, 2);
        }

        [Fact]
        public void No_reminder_when_the_setting_is_zero_and_arguments_are_checked()
        {
            string dir = BalanceSpecTests.BalanceDirectory;
            BalanceConfig config = BalanceLoader.Load(file => file == BalanceLoader.SafetyFile
                ? File.ReadAllText(Path.Combine(dir, file)).Replace("\"break_reminder_minutes\": 30", "\"break_reminder_minutes\": 0", StringComparison.Ordinal)
                : File.ReadAllText(Path.Combine(dir, file)));
            var safety = new SafetySession(config.Safety);

            Assert.Equal(0, config.Safety.BreakReminderMinutes);
            Assert.True(float.IsPositiveInfinity(safety.BreakReminderSecondsLeft));
            Assert.Equal(SafetyEvents.None, safety.Update(_pose, 4000f, false));
            Assert.Throws<ArgumentNullException>(() => new SafetySession(null!));
            Assert.Throws<ArgumentNullException>(() => safety.Update(null!, Dt, false));
        }
    }
}
