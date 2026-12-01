using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B : Arrivée et Détruit.</summary>
    public class RobotLifecycleTests
    {
        [Fact]
        public void Arriving_ends_after_the_1_5_s_drop_effect_then_Advancing()
        {
            var world = new RobotWorld();
            Robot robot = world.Spawn(RobotType.Soldier, 0f, 20f);
            Assert.Equal(RobotState.Arriving, robot.State);

            world.Tick(44);
            Assert.Equal(RobotState.Arriving, robot.State);
            Assert.Empty(world.Events);

            world.Tick();
            Assert.Equal(RobotState.Advancing, robot.State);
            RobotEvent arrived = Assert.Single(world.Events);
            Assert.Equal(RobotEventKind.Arrived, arrived.Kind);
            Assert.Equal(robot.Id, arrived.RobotId);
        }

        [Fact]
        public void Arriving_is_invulnerable_during_the_first_0_5_s()
        {
            var world = new RobotWorld();
            Robot robot = world.Spawn(RobotType.Soldier, 0f, 20f);

            world.Tick(14);
            Assert.False(world.System.ApplyDamage(robot.Id, 10, "p1"));
            Assert.Equal(100, robot.Health);

            world.Tick();
            Assert.True(world.System.ApplyDamage(robot.Id, 10, "p1"));
            Assert.Equal(90, robot.Health);
            Assert.Equal(RobotState.Arriving, robot.State);
        }

        [Fact]
        public void Destroyed_awards_points_on_entry_and_only_once()
        {
            var world = new RobotWorld();
            Robot robot = world.Arrived(RobotType.Soldier, 0f, 20f);
            world.Events.Clear();

            Assert.True(world.System.ApplyDamage(robot.Id, 100, "p2"));
            Assert.Equal(RobotState.Destroyed, robot.State);
            RobotEvent destroyed = Assert.Single(world.Events);
            Assert.Equal(RobotEventKind.Destroyed, destroyed.Kind);
            Assert.Equal(25, destroyed.Amount);
            Assert.Equal("p2", destroyed.PlayerId);

            Assert.False(world.System.ApplyDamage(robot.Id, 100, "p1"));
            world.Tick(60);
            Assert.Single(world.Events);
        }

        [Fact]
        public void Destroyed_explodes_for_1_s_then_the_robot_is_removed()
        {
            var world = new RobotWorld();
            Robot robot = world.Arrived(RobotType.Scout, 0f, 20f);
            world.System.ApplyDamage(robot.Id, 40, "p1");

            world.Tick(29);
            Assert.Same(robot, world.System.Find(robot.Id));
            Assert.Equal(RobotState.Destroyed, robot.State);

            world.Tick();
            Assert.Null(world.System.Find(robot.Id));
            Assert.Empty(world.System.Robots);
        }
    }
}
