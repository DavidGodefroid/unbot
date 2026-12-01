using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Modèle du robot et événements émis par le système.</summary>
    public class RobotModelTests
    {
        private static readonly RobotsConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).Robots;

        [Theory]
        [InlineData(RobotType.Scout, 40, 0.2f)]
        [InlineData(RobotType.Soldier, 100, 1.3f)]
        [InlineData(RobotType.Brute, 250, 1.2f)]
        [InlineData(RobotType.Marksman, 80, 1.4f)]
        public void A_new_robot_arrives_with_full_health_and_its_muzzle_above_its_position(RobotType type, int health, float muzzleHeight)
        {
            var robot = new Robot(7, Config[type], new Vector3(1f, 0f, 2f));

            Assert.Equal(7u, robot.Id);
            Assert.Equal(type, robot.Type);
            Assert.Equal(RobotState.Arriving, robot.State);
            Assert.Equal(health, robot.Health);
            Assert.Equal(new Vector3(1f, muzzleHeight, 2f), robot.Muzzle);
            Assert.Null(robot.TargetPlayerId);
            Assert.False(robot.HasAttackToken);
        }

        [Theory]
        [InlineData(true, true, true)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        public void A_shot_hits_only_with_a_clear_line_and_within_range(bool lineClear, bool inRange, bool hits)
        {
            RobotEvent fired = RobotEvent.Fired(3, "p1", new Vector3(0f, 1.3f, 4f), lineClear, inRange, 6, 12);

            Assert.Equal(RobotEventKind.Fired, fired.Kind);
            Assert.Equal(3u, fired.RobotId);
            Assert.Equal("p1", fired.PlayerId);
            Assert.Equal(new Vector3(0f, 1.3f, 4f), fired.Muzzle);
            Assert.Equal(6, fired.Amount);
            Assert.Equal(12u, fired.ShotSeq);
            Assert.Equal(hits, fired.Hits);
        }

        [Fact]
        public void Other_events_carry_their_robot_and_player_and_never_hit()
        {
            RobotEvent destroyed = RobotEvent.Destroyed(5, 25, "p2");
            Assert.Equal((RobotEventKind.Destroyed, 5u, "p2", 25), (destroyed.Kind, destroyed.RobotId, destroyed.PlayerId, destroyed.Amount));
            Assert.Equal(RobotEventKind.AimStarted, RobotEvent.AimStarted(5, "p1").Kind);
            Assert.Equal("p1", RobotEvent.AimInterrupted(5, "p1").PlayerId);
            Assert.Null(RobotEvent.Arrived(4).PlayerId);
            Assert.False(destroyed.Hits);
            Assert.Contains("Arrived #4", RobotEvent.Arrived(4).ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public void Player_view_and_default_options()
        {
            var view = new RobotPlayerView("p1", new Vector3(0f, 1.6f, 0f), standing: false);
            var options = new RobotSystemOptions();

            Assert.Equal(("p1", 1.6f, false), (view.PlayerId, view.CameraPosition.Y, view.Standing));
            Assert.Equal(0.5f, options.ReplanIntervalSeconds);
            Assert.Equal(2, options.MaxPathSearchesPerTick);
            Assert.True(options.PathMaxExploredNodes > 0 && options.PathMaxRadiusMeters > 0f);
            Assert.True(options.DecisionIntervalSeconds > 0f && options.CoverCandidates > 0 && options.RepositionSamples > 0);
        }
    }
}
