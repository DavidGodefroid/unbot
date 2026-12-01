using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B : Avance par le chemin A*, robot sans chemin. Annexe A : vitesse et distance de combat.</summary>
    public class RobotMovementTests
    {
        /// <summary>Sol de 6 × 19 m coupé sur toute sa largeur, en z, par un mur de cette hauteur ; joueur en (0, 0).</summary>
        private static RobotWorld Walled(float wallHeight, float z = 2f)
        {
            var geometry = new FakeWorldGeometry(-3f, -3f, 3f, 16f);
            geometry.AddBox(new Vector3(-3f, 0f, z), new Vector3(3f, wallHeight, z + 0.4f));
            return new RobotWorld(geometry).Player("p1", 0f, 0f);
        }

        private static float Distance(Robot robot)
        {
            return new Vector2(robot.Position.X - 0.1f, robot.Position.Z - 0.1f).Length();
        }

        // Annexe A, tableau « Robots » : vitesse au sol, mesurée sur 2 s de ligne droite.
        [Theory]
        [InlineData(RobotType.Soldier, 1.4f)]
        [InlineData(RobotType.Brute, 0.9f)]
        [InlineData(RobotType.Marksman, 1.0f)]
        public void A_ground_speed(RobotType type, float metersPerSecond)
        {
            RobotWorld world = new RobotWorld().Player("p1", 0.1f, 0.1f);
            Robot robot = world.Arrived(type, 0.1f, 20.1f);
            world.Tick(5);
            Vector3 from = robot.Position;

            world.Tick(60);

            Assert.Equal(RobotState.Advancing, robot.State);
            Assert.Equal(2f * metersPerSecond, from.Z - robot.Position.Z, 3);
            Assert.Equal(0.1f, robot.Position.X, 3);
            Assert.Equal(0f, robot.Position.Y);
            Assert.Equal(MathF.PI, MathF.Abs(robot.Yaw), 3);
        }

        // Annexe A : distance de combat visée, et section 11 : engagement à 12 m au plus.
        [Theory]
        [InlineData(RobotType.Soldier, 12f)]
        [InlineData(RobotType.Brute, 5f)]
        public void A_combat_distance_robot_walks_until_its_maximum_then_aims(RobotType type, float maxDistance)
        {
            RobotWorld world = new RobotWorld().Player("p1", 0.1f, 0.1f);
            Robot robot = world.Arrived(type, 0.1f, 20.1f);

            world.TickUntil(robot, RobotState.Aiming);

            // Arrêt au premier pas sous la distance : à un pas de marche près (5 cm au plus).
            Assert.InRange(Distance(robot), maxDistance - 0.05f, maxDistance);
        }

        [Fact]
        public void Advancing_follows_the_A_star_path_around_an_obstacle()
        {
            var geometry = new FakeWorldGeometry(-3f, -3f, 3f, 12f);
            geometry.AddBox(new Vector3(-3f, 0f, 2f), new Vector3(1f, 2.5f, 2.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", -2f, 0f);
            Robot brute = world.Arrived(RobotType.Brute, -2f, 5f);
            Assert.False(world.LineClear(brute, "p1"));
            world.AfterTick = () => Assert.True(geometry.IsWalkable(brute.Position));

            world.TickUntil(brute, RobotState.Aiming);

            // Le seul passage est à droite du mur, entre x = 1 et x = 3.
            Assert.True(brute.Position.X > 0f);
            Assert.True(world.LineClear(brute, "p1"));
        }

        [Fact]
        public void Without_a_possible_path_the_robot_stays_put_and_fires_from_there_if_the_line_is_clear()
        {
            RobotWorld world = Walled(0.5f, z: 6f);
            Robot brute = world.Arrived(RobotType.Brute, 0.1f, 8.1f);
            Vector3 spawn = brute.Position;

            world.TickUntil(brute, RobotState.Firing);

            // Le muret lui interdit toute case à portée, pas la ligne de tir : il tire de là, hors de portée du fusil à pompe.
            Assert.Equal(spawn, brute.Position);
            RobotEvent fired = Assert.Single(world.Of(RobotEventKind.Fired));
            Assert.True(fired.LineClear);
            Assert.False(fired.InRange);
        }

        [Fact]
        public void Without_a_possible_path_nor_a_clear_line_the_robot_stays_put_and_does_not_fire()
        {
            RobotWorld world = Walled(2.5f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 11.1f);
            Vector3 spawn = soldier.Position;

            world.Tick(RobotWorld.Steps(20f));

            Assert.Equal(spawn.Z, soldier.Position.Z, 0);
            Assert.Empty(world.Of(RobotEventKind.AimStarted));
        }

        [Fact]
        public void Path_searches_are_capped_per_tick()
        {
            var events = new List<RobotEvent>();
            var system = new RobotSystem(RobotWorld.Config, events, new RobotSystemOptions { MaxPathSearchesPerTick = 1 });
            var geometry = new FakeWorldGeometry(-30f, -30f, 30f, 30f);
            var players = new[] { new RobotPlayerView("p1", new Vector3(0.1f, 1.6f, 0.1f), true) };
            var random = new Simulation.SeededRandom(1);
            for (uint id = 1; id <= 4; id++)
            {
                system.Spawn(id, RobotType.Brute, new Vector3(id, 0f, 20.1f));
            }

            for (int n = 0; n < 45; n++)
            {
                system.Tick(RobotWorld.Dt, geometry, players, 1, random);
            }

            // Un seul A* par pas : les robots partent l'un après l'autre, dans l'ordre des identifiants.
            for (int moving = 1; moving <= 4; moving++)
            {
                system.Tick(RobotWorld.Dt, geometry, players, 1, random);
                Assert.Equal(moving, system.Robots.Count(r => r.Position.Z < 20.1f));
                Assert.True(system.Robots[moving - 1].Position.Z < 20.1f);
            }
        }

        [Fact]
        public void A_robot_follows_its_target_and_replans_at_most_every_half_second()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0.1f, 0.1f);
            Robot brute = world.Arrived(RobotType.Brute, 0.1f, 15.1f);
            world.Tick(10);

            world.Player("p1", 10.1f, 15.1f);
            world.Tick(5);
            Assert.Equal(0.1f, brute.Position.X, 3);

            world.TickUntil(brute, RobotState.Aiming);
            Assert.InRange(brute.Position.X, 5f, 5.4f);
        }

        [Fact]
        public void An_obstacle_appearing_on_the_path_forces_a_new_path()
        {
            var geometry = new FakeWorldGeometry(-3f, -3f, 3f, 12f);
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot brute = world.Arrived(RobotType.Brute, 0.1f, 10.1f);
            world.Tick(30);
            world.AfterTick = () => Assert.True(geometry.IsWalkable(brute.Position));

            geometry.AddBox(new Vector3(-3f, 0f, 7f), new Vector3(2f, 2.5f, 7.4f));
            world.TickUntil(brute, RobotState.Aiming);

            Assert.True(brute.Position.Z < 7f);
        }

        // Section 11 : « les robots engagent à 12 m au plus », y compris un robot sans chemin.
        [Theory]
        [InlineData(11.9f, true)]
        [InlineData(12.1f, false)]
        public void A_robot_without_a_path_only_engages_within_12_m(float z, bool engages)
        {
            RobotWorld world = Walled(0.5f, z: 6f);
            Robot brute = world.Arrived(RobotType.Brute, 0f, z);

            world.Tick(RobotWorld.Steps(5f));

            Assert.Equal(z, brute.Position.Z);
            Assert.Equal(engages, world.Of(RobotEventKind.AimStarted).Count > 0);
        }

        [Fact]
        public void Robots_reach_a_player_whose_camera_is_above_a_car_hood_and_hit()
        {
            // La caméra surplombe une case non marchable : le but est une case marchable à portée, pas celle du joueur.
            RobotWorld world = new RobotWorld(FakeWorldGeometry.Street()).Player("p1", -2.1f, 4f);
            Assert.False(world.Geometry.IsWalkable(world.Players[0].CameraPosition));
            var brutes = new List<Robot>();
            for (int n = 0; n < 4; n++)
            {
                brutes.Add(world.Spawn(RobotType.Brute, 0.5f + n, 11f + (n * 0.2f)));
            }

            world.AfterTick = () => Assert.All(brutes, b => Assert.True(world.Geometry.IsWalkable(b.Position)));
            world.Tick(RobotWorld.Steps(60f));

            List<RobotEvent> fired = world.Of(RobotEventKind.Fired);
            Assert.Equal(4, fired.Select(e => e.RobotId).Distinct().Count());
            Assert.All(fired, shot => Assert.True(shot.InRange));
            Assert.True(fired.Count(shot => shot.Hits) > fired.Count / 2);
        }

        [Theory]
        [InlineData(0f, 0f)]
        [InlineData(0f, 2.1f)]
        public void In_the_living_room_a_Brute_reaches_a_player_leaning_over_the_table_or_the_sofa(float x, float z)
        {
            RobotWorld world = new RobotWorld(FakeWorldGeometry.LivingRoom()).Player("p1", x, z);
            Assert.False(world.Geometry.IsWalkable(world.Players[0].CameraPosition));
            Robot brute = world.Arrived(RobotType.Brute, -1.9f, -2.3f);
            world.AfterTick = () => Assert.True(world.Geometry.IsWalkable(brute.Position));

            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == 2);

            Assert.All(world.Of(RobotEventKind.Fired), shot => Assert.True(shot.Hits));
        }

        [Fact]
        public void Path_searches_stay_within_the_budget_when_12_robots_flank_a_wall()
        {
            // Mur long entre les robots et le joueur : tous doivent contourner en même temps.
            var geometry = new FakeWorldGeometry(-12f, -4f, 12f, 12f);
            geometry.AddBox(new Vector3(-8f, 0f, 3f), new Vector3(8f, 2.5f, 3.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            for (int n = 0; n < 12; n++)
            {
                world.Spawn(n % 2 == 0 ? RobotType.Soldier : RobotType.Scout, -5.5f + n, 8.1f);
            }

            int most = 0;
            world.AfterTick = () => most = Math.Max(most, world.System.PathSearchesLastTick);
            world.Tick(RobotWorld.Steps(40f));

            Assert.Equal(2, most);
            Assert.Equal(12, world.Of(RobotEventKind.Fired).Select(e => e.RobotId).Distinct().Count());
        }

        [Fact]
        public void An_unreachable_player_costs_a_bounded_number_of_searches()
        {
            // Mur sur toute la largeur, robots à plus de 12 m : aucune case à portée n'est atteignable.
            RobotWorld world = Walled(2.5f, z: 2f);
            for (int n = 0; n < 6; n++)
            {
                world.Spawn(RobotType.Brute, -2.5f + n, 15.5f);
            }

            int searches = 0;
            world.AfterTick = () => searches += world.System.PathSearchesLastTick;
            world.Tick(RobotWorld.Steps(60f));

            // Délai doublé à chaque échec : 0,5 s, 1 s, 2 s, 4 s puis 8 s, soit 11 recherches au plus par robot en 60 s.
            Assert.InRange(searches, 6, 6 * 11);
            Assert.Empty(world.Of(RobotEventKind.AimStarted));

            // La cible change de case : la recherche reprend à la cadence normale.
            searches = 0;
            world.Player("p1", 1f, 0f);
            world.Tick(RobotWorld.Steps(1f));
            Assert.InRange(searches, 6, 12);
        }
    }
}
