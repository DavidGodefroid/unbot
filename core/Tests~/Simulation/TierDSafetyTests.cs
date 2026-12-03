using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Pauses du niveau D (ADR 0016, point 10) : le mouvement détecté par l'appli réutilise la raison
    /// <see cref="PauseReason.Speed"/>, met en pause aussitôt, et la reprise exige <c>still_s</c> sans mouvement.</summary>
    public class TierDSafetyTests
    {
        private const float Dt = 1f / 30f;

        private static readonly SafetyConfig Safety = SimWorld.Config.Safety;

        private readonly FakePlayerPose _pose = new FakePlayerPose(new Vector3(0f, 1.4f, 0f));

        private static int StillSteps => SimWorld.Steps(TierDTests.TierD.MotionPauseStillSeconds);

        [Fact]
        public void Motion_pauses_at_once_and_resume_needs_still_s_without_motion()
        {
            Assert.Equal(1f, TierDTests.TierD.MotionPauseStillSeconds);
            var safety = new SafetySession(Safety, TierDTests.TierD);

            Assert.Equal(SafetyEvents.Paused, safety.Update(_pose, Dt, false, motionDetected: true));
            Assert.Equal(PauseReason.Speed, safety.Reason);
            Assert.False(safety.CanResume);

            for (int i = 0; i < StillSteps - 1; i++)
            {
                Assert.Equal(SafetyEvents.None, safety.Update(_pose, Dt, true, motionDetected: false));
            }

            Assert.True(safety.IsPaused);
            Assert.Equal(SafetyEvents.Resumed, safety.Update(_pose, Dt, true, motionDetected: false));
            Assert.False(safety.IsPaused);
        }

        [Fact]
        public void Motion_during_the_pause_restarts_the_still_count()
        {
            var safety = new SafetySession(Safety, TierDTests.TierD);
            safety.Update(_pose, Dt, false, motionDetected: true);
            for (int i = 0; i < StillSteps - 1; i++)
            {
                safety.Update(_pose, Dt, false, motionDetected: false);
            }

            Assert.Equal(SafetyEvents.None, safety.Update(_pose, Dt, true, motionDetected: true));
            Assert.Equal(PauseReason.Speed, safety.Reason);
            Assert.False(safety.CanResume);
        }

        [Fact]
        public void Sensor_silence_and_dark_camera_reuse_the_tracking_and_light_reasons()
        {
            var safety = new SafetySession(Safety, TierDTests.TierD);
            _pose.IsTracking = false;
            Assert.Equal(SafetyEvents.Paused, safety.Update(_pose, Dt, false, motionDetected: false));
            Assert.Equal(PauseReason.TrackingLost, safety.Reason);

            _pose.IsTracking = true;
            _pose.IsLightSufficient = false;
            safety.Update(_pose, Dt, true, motionDetected: false);
            Assert.Equal(PauseReason.LowLight, safety.Reason);
        }

        [Fact]
        public void Without_tier_d_settings_the_motion_signal_is_ignored()
        {
            var safety = new SafetySession(Safety);

            Assert.Equal(SafetyEvents.None, safety.Update(_pose, Dt, false, motionDetected: true));
            Assert.False(safety.IsPaused);
            Assert.Throws<ArgumentNullException>(() => new SafetySession(Safety, (TierDConfig)null!));
        }

        [Theory]
        [InlineData(DeviceTier.A, false)]
        [InlineData(DeviceTier.C, false)]
        [InlineData(DeviceTier.D, true)]
        public void The_simulation_pauses_on_motion_at_tier_d_only(DeviceTier tier, bool pauses)
        {
            SimWorld world = TierDTests.World(tier, SimWorld.OpenRoom());
            world.Step(10);

            world.Sim.MotionDetected = true;
            world.Step();

            Assert.Equal(pauses ? GameState.Paused : GameState.Scanning, world.Sim.State);
            Assert.Equal(pauses ? PauseReason.Speed : PauseReason.None, world.Sim.PauseReason);
            Assert.Equal(pauses ? 1 : 0, world.Count(GameEventKind.Paused));
        }

        [Fact]
        public void At_tier_d_the_simulation_resumes_only_after_still_s()
        {
            SimWorld world = TierDTests.World(DeviceTier.D, SimWorld.OpenRoom());
            world.Sim.MotionDetected = true;
            world.Step();
            world.Sim.MotionDetected = false;

            world.Step(StillSteps - 1, new PlayerInput(resume: true));
            Assert.Equal(GameState.Paused, world.Sim.State);
            world.Step(new PlayerInput(resume: true));
            Assert.Equal(GameState.Scanning, world.Sim.State);
            Assert.Equal(1, world.Count(GameEventKind.Resumed));
        }
    }
}
