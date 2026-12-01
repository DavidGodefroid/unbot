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
    /// <summary>Annexe A et annexe B : l'Éclaireur vole, tourne autour de sa cible et ne se met jamais à couvert.</summary>
    public class RobotScoutTests
    {
        private static float Distance(Robot robot)
        {
            return new Vector2(robot.Position.X - 0.1f, robot.Position.Z - 0.1f).Length();
        }

        private static float Bearing(Robot robot)
        {
            return MathF.Atan2(robot.Position.X - 0.1f, robot.Position.Z - 0.1f);
        }

        [Fact]
        public void A_scout_flies_at_2_5_m_per_second_until_8_m_from_its_target_then_aims()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0.1f, 0.1f);
            Robot scout = world.Arrived(RobotType.Scout, 0.1f, 20.1f);
            Vector3 from = scout.Position;

            world.Tick(60);
            Assert.Equal(5f, from.Z - scout.Position.Z, 3);
            Assert.Equal(1.5f, scout.Position.Y);

            world.TickUntil(scout, RobotState.Aiming);
            Assert.InRange(Distance(scout), 8f - (2.5f * RobotWorld.Dt), 8f);
        }

        [Fact]
        public void Scout_circles_its_target_at_combat_distance_between_two_shots()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0.1f, 0.1f);
            Robot scout = world.Arrived(RobotType.Scout, 0.1f, 5.1f);
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == 1);
            Assert.Equal(RobotState.Firing, scout.State);
            world.Tick();
            Assert.Equal(RobotState.Repositioning, scout.State);
            float turned = 0f;
            float bearing = Bearing(scout);
            Vector3 last = scout.Position;
            float flown = 0f;
            world.AfterTick = () =>
            {
                Assert.InRange(Distance(scout), 4.99f, 5.01f);
                turned += Bearing(scout) - bearing;
                bearing = Bearing(scout);
                flown += Vector3.Distance(last, scout.Position);
                last = scout.Position;
            };

            // Pause entre deux tirs de 2,5 s : la Visée reprend 76 pas après le tir, dont 75 en orbite.
            Assert.Equal(75, world.TickUntil(scout, RobotState.Aiming));

            // 2,5 m/s sur un cercle de 5 m : un demi-radian par seconde au plus (moins quand il
            // change de hauteur), toujours dans le même sens.
            Assert.Equal(6.25f, flown, 2);
            Assert.InRange(MathF.Abs(turned), 1f, 1.26f);
        }

        [Fact]
        public void Scout_stays_between_1_5_and_2_5_m_high_out_of_obstacles_and_never_enters_InCover()
        {
            RobotWorld world = new RobotWorld(FakeWorldGeometry.Street(), seed: 7).Player("p1", 0f, 0f);
            Robot scout = world.Arrived(RobotType.Scout, -3f, 10f);
            var heights = new HashSet<float>();
            world.AfterTick = () =>
            {
                Assert.InRange(scout.Position.Y, 1.5f, 2.5f);
                Assert.False(world.Geometry.IsOccupied(scout.Position));
                Assert.NotEqual(RobotState.InCover, scout.State);
                heights.Add(MathF.Round(scout.CruiseHeight, 3));
            };

            world.Tick(RobotWorld.Steps(60f));

            Assert.True(heights.Count > 3);
            Assert.True(world.Of(RobotEventKind.Fired).Count >= 10);
        }

        [Fact]
        public void Scout_with_cover_nearby_keeps_circling_until_it_has_a_clear_line()
        {
            var geometry = new FakeWorldGeometry(-10f, -10f, 10f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, 5f), new Vector3(1f, 3f, 5.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot scout = world.Arrived(RobotType.Scout, 0.1f, 7.1f);
            Assert.False(world.LineClear(scout, "p1"));
            world.AfterTick = () => Assert.NotEqual(RobotState.InCover, scout.State);

            world.TickUntil(scout, RobotState.Firing, 20f);

            Assert.True(world.Of(RobotEventKind.Fired)[0].Hits);
            Assert.Equal(7f, Distance(scout), 2);
        }

        [Fact]
        public void Scout_too_close_backs_off_to_its_3_m_minimum_combat_distance()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0.1f, 0.1f);
            Robot scout = world.Arrived(RobotType.Scout, 0.1f, 1.1f);

            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == 2);

            Assert.Equal(3f, Distance(scout), 2);
        }

        [Fact]
        public void Scout_blocked_by_an_obstacle_turns_the_other_way()
        {
            // Deux murs hauts coupent le cercle de 5 m de part et d'autre de l'Éclaireur.
            var geometry = new FakeWorldGeometry(-10f, -10f, 10f, 10f);
            geometry.AddBox(new Vector3(2f, 0f, 2f), new Vector3(2.4f, 3f, 8f));
            geometry.AddBox(new Vector3(-2.4f, 0f, 2f), new Vector3(-2f, 3f, 8f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot scout = world.Arrived(RobotType.Scout, 0.1f, 5.1f);
            int turns = 0;
            int sign = 0;
            world.AfterTick = () =>
            {
                Assert.False(geometry.IsOccupied(scout.Position));
                Assert.InRange(scout.Position.X, -2f, 2f);
                turns += sign != 0 && scout.OrbitSign != sign ? 1 : 0;
                sign = scout.OrbitSign;
            };

            world.Tick(RobotWorld.Steps(30f));

            Assert.True(turns >= 2);
            Assert.True(world.Of(RobotEventKind.Fired).Count >= 5);
        }
    }
}
