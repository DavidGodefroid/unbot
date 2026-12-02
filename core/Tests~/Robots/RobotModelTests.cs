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

        // Le canon est à muzzle_height_m de la base du corps. La position de l'Éclaireur est le centre de
        // son corps (0,4 m de haut), sa base 0,2 m plus bas : son canon (0,2 m) est donc à sa position.
        [Theory]
        [InlineData(RobotType.Scout, 40, 0f)]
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

        [Fact]
        public void Body_points_follow_one_convention_feet_on_the_ground_or_centre_in_flight()
        {
            // Soldat : 1,7 m de haut, point faible à 1,55 m, canon à 1,3 m, mesurés depuis le sol.
            RobotConfig soldier = Config[RobotType.Soldier];
            var ground = new Vector3(1f, 0f, 2f);
            Assert.Equal(ground, RobotBody.BaseOf(soldier, ground));
            Assert.Equal(new Vector3(1f, 1.7f, 2f), RobotBody.TopOf(soldier, ground));
            Assert.Equal(new Vector3(1f, 0.85f, 2f), RobotBody.CenterOf(soldier, ground));
            Assert.Equal(new Vector3(1f, 1.55f, 2f), RobotBody.WeakPointOf(soldier, ground));
            Assert.Equal(new Vector3(1f, 1.3f, 2f), RobotBody.MuzzleOf(soldier, ground));

            // Éclaireur : 0,4 m de haut, point faible et canon à 0,2 m de la base ; position = centre.
            RobotConfig scout = Config[RobotType.Scout];
            var flying = new Vector3(1f, 2f, 2f);
            Assert.Equal(1.8f, RobotBody.BaseOf(scout, flying).Y, 5);
            Assert.Equal(2.2f, RobotBody.TopOf(scout, flying).Y, 5);
            Assert.Equal(2f, RobotBody.CenterOf(scout, flying).Y, 5);
            Assert.Equal(2f, RobotBody.WeakPointOf(scout, flying).Y, 5);
            Assert.Equal(2f, RobotBody.MuzzleOf(scout, flying).Y, 5);
            Assert.Equal(-0.2f, RobotBody.BaseOffset(scout), 5);
            Assert.Equal(0f, RobotBody.MuzzleOffset(scout), 5);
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
            RobotEvent interrupted = RobotEvent.AimInterrupted(5, "p1", RobotAimInterruption.Damage);
            Assert.Equal(("p1", RobotAimInterruption.Damage), (interrupted.PlayerId, interrupted.Reason));
            Assert.Equal(RobotAimInterruption.None, destroyed.Reason);
            Assert.Null(RobotEvent.Arrived(4).PlayerId);
            Assert.False(destroyed.Hits);
            Assert.Contains("Arrived #4", RobotEvent.Arrived(4).ToString(), StringComparison.Ordinal);
        }
    }
}
