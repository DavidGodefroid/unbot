using System;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests
{
    public class ManualClockAndPoseTests
    {
        [Fact]
        public void Clock_only_moves_when_advanced()
        {
            var clock = new ManualClock(10d);
            Assert.Equal(10d, clock.ElapsedSeconds);

            clock.Advance(1d / 30d);
            clock.Advance(0d);

            Assert.Equal(10d + (1d / 30d), ((IClock)clock).ElapsedSeconds);
        }

        [Theory]
        [InlineData(-0.1)]
        [InlineData(double.NaN)]
        public void Clock_never_goes_back(double seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ManualClock().Advance(seconds));
        }

        [Fact]
        public void Pose_defaults_are_a_tracked_still_player()
        {
            var pose = new FakePlayerPose(new Vector3(1f, 1.6f, 2f));

            Assert.True(pose.IsTracking);
            Assert.True(pose.IsLightSufficient);
            Assert.Equal(new Vector3(1f, 1.6f, 2f), pose.Position);
            Assert.Equal(Quaternion.Identity, pose.Rotation);
            Assert.Equal(Vector3.Zero, pose.Velocity);
        }

        [Fact]
        public void Pose_can_be_changed_during_a_test()
        {
            var pose = new FakePlayerPose(new Vector3(0f, 1.6f, 0f)) { IsTracking = false, IsLightSufficient = false };
            Assert.False(pose.IsTracking);
            Assert.False(pose.IsLightSufficient);

            pose.Move(new Vector3(2f, 0f, 0f), 0.5f);

            Assert.Equal(new Vector3(1f, 1.6f, 0f), pose.Position);
            Assert.Equal(new Vector3(2f, 0f, 0f), pose.Velocity);
        }

        [Fact]
        public void LookAt_its_own_position_keeps_the_rotation()
        {
            var pose = new FakePlayerPose(new Vector3(1f, 1.6f, 1f));
            pose.LookAt(new Vector3(4f, 1.6f, 1f));
            Quaternion before = pose.Rotation;

            pose.LookAt(pose.Position);
            pose.LookAt(new Vector3(float.NaN, 0f, 0f));

            Assert.Equal(before, pose.Rotation);
        }

        [Theory]
        [InlineData(3f, 1.6f, 0f)]
        [InlineData(-2f, 0f, 5f)]
        [InlineData(1f, 3f, -4f)]
        public void LookAt_points_the_forward_axis_at_the_target(float x, float y, float z)
        {
            var pose = new FakePlayerPose(new Vector3(1f, 1.6f, 1f));
            var target = new Vector3(x, y, z);

            pose.LookAt(target);

            Vector3 forward = new Pose(pose.Position, pose.Rotation).Forward;
            Vector3 expected = Vector3.Normalize(target - pose.Position);
            Assert.True(Vector3.Distance(expected, forward) < 1e-5f, $"{forward} au lieu de {expected}");
        }
    }
}
