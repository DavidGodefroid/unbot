using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B, puce « choix de cible en escouade ».</summary>
    public class RobotTargetingTests
    {
        /// <summary>Un mur haut cache du robot (en z = 10) tout joueur placé en x &lt; 0 et z &lt; 4.</summary>
        private static RobotWorld HalfWall()
        {
            var geometry = new FakeWorldGeometry(-30f, -30f, 30f, 30f);
            geometry.AddBox(new Vector3(-30f, 0f, 4f), new Vector3(0f, 2.5f, 4.4f));
            return new RobotWorld(geometry);
        }

        [Fact]
        public void Target_is_the_nearest_standing_player_with_a_clear_line()
        {
            RobotWorld world = HalfWall().Player("hidden", -2f, 2f).Player("far", 6f, -4f).Player("near", 6f, 2f);
            Robot brute = world.Arrived(RobotType.Brute, 2f, 10f);

            world.Tick();

            Assert.False(world.LineClear(brute, "hidden"));
            Assert.Equal("near", brute.TargetPlayerId);
        }

        [Fact]
        public void Without_a_clear_line_to_anyone_the_target_is_the_nearest_standing_player()
        {
            RobotWorld world = HalfWall().Player("far", -9f, 0f).Player("near", -2f, 2f).Player("down", -2f, 3f, standing: false);
            Robot brute = world.Arrived(RobotType.Brute, -3f, 10f);

            world.Tick();

            Assert.Equal("near", brute.TargetPlayerId);
        }

        [Fact]
        public void Two_players_at_the_same_distance_the_first_in_the_list_wins()
        {
            RobotWorld world = new RobotWorld().Player("b", -3f, 0f).Player("a", 3f, 0f);
            Robot brute = world.Arrived(RobotType.Brute, 0f, 20f);

            world.Tick();

            Assert.Equal("b", brute.TargetPlayerId);
        }

        [Fact]
        public void Target_changes_at_most_every_4_s()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f).Player("p2", 20f, 0f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0f, 28f);
            world.Tick();
            Assert.Equal("p1", soldier.TargetPlayerId);

            // p2 devient le plus proche une demi-seconde plus tard : le robot garde p1 jusqu'à 4 s.
            world.Tick(15);
            world.Player("p2", 0f, 14f);
            world.Tick(104);
            Assert.Equal("p1", soldier.TargetPlayerId);

            world.Tick();
            Assert.Equal("p2", soldier.TargetPlayerId);

            // Et p2 est gardé 4 s à son tour, même si p1 redevient le plus proche.
            world.Player("p1", 0f, 16f);
            world.Tick(119);
            Assert.Equal("p2", soldier.TargetPlayerId);
            world.Tick(15);
            Assert.Equal("p1", soldier.TargetPlayerId);
        }
    }
}
