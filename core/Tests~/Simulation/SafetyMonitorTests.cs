using System.Numerics;
using Game.Core.Balance;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Pauses de sécurité (docs/spec.md, section 7) : 15 km/h pendant 3 s, suivi perdu,
    /// luminosité trop faible, reprise manuelle.</summary>
    public class SafetyMonitorTests
    {
        private const float Dt = 1f / 30f;

        private static readonly SafetyConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).Safety;

        private readonly FakePlayerPose _pose = new FakePlayerPose(new Vector3(0f, 1.6f, 0f));
        private readonly SafetyMonitor _monitor = new SafetyMonitor(Config);

        private static Vector3 Kmh(float kmh) => new Vector3(kmh / 3.6f, 0f, 0f);

        private int StepsUntilPaused(int max)
        {
            for (int n = 1; n <= max; n++)
            {
                _monitor.Update(_pose, Dt, false);
                if (_monitor.IsPaused)
                {
                    return n;
                }
            }

            return -1;
        }

        [Fact]
        public void Spec_values_are_15_kmh_for_3_seconds()
        {
            Assert.Equal(15f, Config.SpeedPauseKmh);
            Assert.Equal(3f, Config.SpeedPauseDurationSeconds);
        }

        [Fact]
        public void Above_15_kmh_for_3_seconds_pauses_on_the_90th_step()
        {
            _pose.Velocity = Kmh(16f);

            Assert.Equal(90, StepsUntilPaused(200));
            Assert.Equal(PauseReason.Speed, _monitor.Reason);
        }

        [Fact]
        public void Above_15_kmh_for_2_9_seconds_does_not_pause()
        {
            _pose.Velocity = Kmh(40f);
            Assert.Equal(-1, StepsUntilPaused(87));

            _pose.Velocity = Vector3.Zero;
            Assert.Equal(-1, StepsUntilPaused(1));

            // Le décompte est reparti de zéro : 2,9 s de plus ne suffisent toujours pas.
            _pose.Velocity = Kmh(40f);
            Assert.Equal(-1, StepsUntilPaused(87));
            Assert.Equal(3, StepsUntilPaused(3));
        }

        [Fact]
        public void Exactly_15_kmh_never_pauses()
        {
            _pose.Velocity = Kmh(15f) * 0.9999f;

            Assert.Equal(-1, StepsUntilPaused(600));
        }

        [Fact]
        public void Speed_counts_in_every_direction()
        {
            _pose.Velocity = new Vector3(0f, 0f, -5f);

            Assert.Equal(90, StepsUntilPaused(200));
        }

        [Fact]
        public void Lost_tracking_pauses_at_once()
        {
            _pose.IsTracking = false;

            Assert.True(_monitor.Update(_pose, Dt, false));
            Assert.Equal(PauseReason.TrackingLost, _monitor.Reason);
        }

        [Fact]
        public void Low_light_pauses_at_once()
        {
            _pose.IsLightSufficient = false;

            Assert.True(_monitor.Update(_pose, Dt, false));
            Assert.Equal(PauseReason.LowLight, _monitor.Reason);
        }

        [Fact]
        public void Resume_is_manual_only()
        {
            _pose.IsTracking = false;
            _monitor.Update(_pose, Dt, false);
            _pose.IsTracking = true;

            for (int n = 0; n < 300; n++)
            {
                Assert.False(_monitor.Update(_pose, Dt, false));
            }

            Assert.Equal(PauseReason.TrackingLost, _monitor.Reason);
            Assert.True(_monitor.Update(_pose, Dt, true));
            Assert.False(_monitor.IsPaused);
            Assert.Equal(PauseReason.None, _monitor.Reason);
        }

        [Fact]
        public void Resume_is_refused_while_tracking_or_light_is_missing()
        {
            _pose.IsLightSufficient = false;
            _monitor.Update(_pose, Dt, false);

            Assert.False(_monitor.Update(_pose, Dt, true));
            Assert.True(_monitor.IsPaused);

            // Une autre cause apparue pendant la pause remplace la raison affichée.
            _pose.IsTracking = false;
            _monitor.Update(_pose, Dt, true);
            Assert.Equal(PauseReason.TrackingLost, _monitor.Reason);
        }

        [Fact]
        public void After_a_speed_pause_a_player_still_too_fast_is_paused_again_3_seconds_later()
        {
            _pose.Velocity = Kmh(20f);
            StepsUntilPaused(200);

            Assert.True(_monitor.Update(_pose, Dt, true));
            Assert.Equal(0f, _monitor.FastSeconds);
            Assert.Equal(90, StepsUntilPaused(200));
        }
    }
}
