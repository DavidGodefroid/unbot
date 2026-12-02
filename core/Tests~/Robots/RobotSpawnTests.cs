using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Apparition, vie et points de chaque robot (section 2), entrées invalides.</summary>
    public class RobotSpawnTests
    {
        // Section 2, tableau « Robots » : colonnes Vie et Points.
        [Theory]
        [InlineData(RobotType.Scout, 40, 10)]
        [InlineData(RobotType.Soldier, 100, 25)]
        [InlineData(RobotType.Brute, 250, 60)]
        [InlineData(RobotType.Marksman, 80, 100)]
        public void S2_health_and_points(RobotType type, int health, int points)
        {
            var world = new RobotWorld();
            Robot robot = world.Arrived(type, 0f, 20f);
            world.Events.Clear();

            world.System.ApplyDamage(robot.Id, health - 1, "p1");
            Assert.Equal(1, robot.Health);
            Assert.Empty(world.Events);

            world.System.ApplyDamage(robot.Id, 1, "p1");
            Assert.Equal(points, Assert.Single(world.Events).Amount);
        }

        [Fact]
        public void Spawn_keeps_robots_sorted_by_id_and_rejects_a_duplicate()
        {
            var world = new RobotWorld();
            world.System.Spawn(7, RobotType.Soldier, Vector3.Zero);
            world.System.Spawn(3, RobotType.Brute, Vector3.Zero);
            world.System.Spawn(5, RobotType.Marksman, Vector3.Zero);

            Assert.Equal(new uint[] { 3, 5, 7 }, world.System.Robots.Select(r => r.Id));
            Assert.Equal(RobotType.Brute, world.System.Find(3)!.Type);
            Assert.Throws<ArgumentException>(() => world.System.Spawn(5, RobotType.Scout, Vector3.Zero));
        }

        [Theory]
        [InlineData(0f, 1.5f)]
        [InlineData(2f, 2f)]
        [InlineData(9f, 2.5f)]
        public void Spawn_puts_the_Scout_between_1_5_and_2_5_m_high(float y, float expected)
        {
            var world = new RobotWorld();
            Robot scout = world.System.Spawn(1, RobotType.Scout, new Vector3(0f, y, 0f));

            // La position est le centre du corps, et le canon de l'Éclaireur y est aussi.
            Assert.Equal(expected, scout.Position.Y);
            Assert.Equal(expected, scout.Muzzle.Y, 4);
        }

        [Fact]
        public void Invalid_input_changes_nothing()
        {
            var world = new RobotWorld();
            Robot robot = world.Arrived(RobotType.Soldier, 0f, 20f);
            world.Events.Clear();

            Assert.False(world.System.ApplyDamage(99, 10, "p1"));
            Assert.False(world.System.ApplyDamage(robot.Id, 0, "p1"));
            world.System.Tick(0f, world.Geometry, world.Players, 1, world.Random);
            world.System.Tick(float.NaN, world.Geometry, world.Players, 1, world.Random);

            Assert.Equal(100, robot.Health);
            Assert.Equal(0f, robot.StateSeconds);
            Assert.Empty(world.Events);
            Assert.Throws<ArgumentNullException>(() => new RobotSystem(null!, new List<RobotEvent>()));
            Assert.Throws<ArgumentNullException>(() => new RobotSystem(RobotWorld.Config, null!));
            Assert.Contains("Arrived #4", RobotEvent.Arrived(4).ToString(), StringComparison.Ordinal);
        }
    }
}
