using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests
{
    public class FakeWorldGeometryQueryTests
    {
        private static readonly Vector3 Player = new Vector3(0f, 1.6f, 0f);
        private static readonly Vector3 PillarMin = new Vector3(2f, 0f, -0.4f);
        private static readonly Vector3 PillarMax = new Vector3(2.6f, 2.5f, 0.4f);

        /// <summary>Sol nu de 10 × 10 m, avec ou sans pilier à 2 m du joueur.</summary>
        private static FakeWorldGeometry Yard(bool pillar, float pillarHeight = 2.5f)
        {
            var world = new FakeWorldGeometry(-5f, -5f, 5f, 5f) { PlayerPosition = Player };
            if (pillar)
            {
                world.AddBox(PillarMin, new Vector3(PillarMax.X, pillarHeight, PillarMax.Z));
            }

            return world;
        }

        private static float Flat(Vector3 a, Vector3 b)
        {
            return new Vector2(a.X - b.X, a.Z - b.Z).Length();
        }

        private static float DistanceToPillar(Vector3 p)
        {
            float dx = MathF.Max(0f, MathF.Max(PillarMin.X - p.X, p.X - PillarMax.X));
            float dz = MathF.Max(0f, MathF.Max(PillarMin.Z - p.Z, p.Z - PillarMax.Z));
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }

        private static List<Vector3> Spawn(FakeWorldGeometry world, float min, float max, float clearance, bool hidden, int maxResults = 10000)
        {
            var results = new List<Vector3>();
            int added = world.FindSpawnPoints(new SpawnQuery(Player, min, max, clearance, hidden, maxResults), results);
            Assert.Equal(results.Count, added);
            return results;
        }

        private static List<Vector3> Cover(FakeWorldGeometry world, Vector3 around, float radius, Vector3 threat, int maxResults = 10000)
        {
            var results = new List<Vector3>();
            int added = world.FindCoverPoints(new CoverQuery(around, radius, threat, 1f, maxResults), results);
            Assert.Equal(results.Count, added);
            return results;
        }

        [Fact]
        public void Spawn_points_respect_distances_and_clearance()
        {
            FakeWorldGeometry world = Yard(pillar: true);

            List<Vector3> points = Spawn(world, 3f, 4f, 0.5f, hidden: false);

            Assert.NotEmpty(points);
            Assert.All(points, p =>
            {
                Assert.Equal(0f, p.Y);
                Assert.True(world.IsWalkable(p));
                Assert.InRange(Flat(p, Player), 3f, 4f);
                Assert.True(DistanceToPillar(p) >= 0.5f);
            });
            Assert.Equal(points.OrderBy(p => Flat(p, Player)).ToList(), points);
            Assert.Equal(points.Count, points.Distinct().Count());

            // Sans dégagement demandé, les cases collées au pilier reviennent.
            Assert.Contains(Spawn(world, 2f, 4f, 0f, hidden: false), p => DistanceToPillar(p) < 0.2f);
        }

        [Fact]
        public void Spawn_points_out_of_sight_come_first()
        {
            FakeWorldGeometry world = Yard(pillar: true);
            bool InSight(Vector3 p) => world.IsLineClear(Player, new Vector3(p.X, world.SpawnSightHeight, p.Z));

            List<Vector3> points = Spawn(world, 3f, 4.5f, 0.5f, hidden: true);

            int hiddenCount = points.Count(p => !InSight(p));
            Assert.InRange(hiddenCount, 1, points.Count - 1);
            Assert.All(points.Take(hiddenCount), p => Assert.False(InSight(p)));
            Assert.All(points.Skip(hiddenCount), p => Assert.True(InSight(p)));
            Assert.All(Spawn(world, 3f, 4.5f, 0.5f, hidden: true, maxResults: hiddenCount), p => Assert.True(p.X > PillarMax.X));
            Assert.Equal(points.Count, Spawn(world, 3f, 4.5f, 0.5f, hidden: false).Count);
        }

        [Fact]
        public void Spawn_returns_zero_when_nothing_is_valid()
        {
            Assert.Empty(Spawn(Yard(pillar: false), 20f, 30f, 0.5f, hidden: true));
            Assert.Empty(Spawn(Yard(pillar: false), 3f, 4f, 0.5f, hidden: true, maxResults: 0));

            // Couloir de 1,2 m : aucun point à 0,7 m des deux murs.
            Assert.Empty(Spawn(FakeWorldGeometry.Corridor(), 0f, 10f, 0.7f, hidden: false));
            Assert.NotEmpty(Spawn(FakeWorldGeometry.Corridor(), 0f, 10f, 0.4f, hidden: false));
        }

        [Fact]
        public void Queries_append_and_honour_max_results()
        {
            FakeWorldGeometry world = Yard(pillar: true);
            var results = new List<Vector3> { Vector3.One };

            Assert.Equal(3, world.FindSpawnPoints(new SpawnQuery(Player, 3f, 4f, 0.5f, false, 3), results));
            Assert.Equal(2, world.FindCoverPoints(new CoverQuery(new Vector3(3f, 0f, 0f), 4f, Player, 1f, 2), results));

            Assert.Equal(6, results.Count);
            Assert.Equal(Vector3.One, results[0]);
        }

        [Fact]
        public void Cover_points_are_walkable_next_to_an_obstacle_and_hidden_from_the_threat()
        {
            FakeWorldGeometry world = Yard(pillar: true);
            var robot = new Vector3(4f, 0f, 1f);

            List<Vector3> points = Cover(world, robot, 3f, Player);

            Assert.NotEmpty(points);
            Assert.All(points, p =>
            {
                Assert.True(world.IsWalkable(p));
                Assert.InRange(DistanceToPillar(p), 0f, 0.2f * 1.5f);
                Assert.False(world.IsLineClear(new Vector3(p.X, 1f, p.Z), Player));
                Assert.True(Flat(p, robot) <= 3f);
            });
            Assert.Equal(points.OrderBy(p => Flat(p, robot)).ToList(), points);
            Assert.Equal(points[0], Cover(world, robot, 3f, Player, maxResults: 1).Single());

            // La couverture dépend de la menace : vue de l'autre côté, les points changent.
            List<Vector3> fromBehind = Cover(world, robot, 3f, new Vector3(4.6f, 1.6f, 0f));
            Assert.NotEmpty(fromBehind);
            Assert.Empty(points.Intersect(fromBehind));
        }

        [Fact]
        public void No_cover_in_an_empty_room_or_out_of_radius_or_behind_something_too_low()
        {
            var robot = new Vector3(4f, 0f, 1f);

            Assert.Empty(Cover(Yard(pillar: false), robot, 10f, Player));
            Assert.Empty(Cover(FakeWorldGeometry.Corridor(), new Vector3(0f, 0f, 3f), 10f, new Vector3(0f, 1.6f, -3.5f)));
            Assert.Empty(Cover(Yard(pillar: true), robot, 0.5f, Player));
            Assert.Empty(Cover(Yard(pillar: true, pillarHeight: 0.8f), robot, 3f, Player));
        }

        [Fact]
        public void Living_room_offers_cover_behind_the_table_only_to_a_crouching_threat()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            var robot = new Vector3(0f, 0f, 1f);

            // La table fait 0,75 m : elle ne coupe pas, à 1 m de haut, la ligne vers un joueur debout.
            Assert.Empty(Cover(room, robot, 2f, room.PlayerPosition));
            Assert.Contains(new Vector3(0.1f, 0f, 0.5f), Cover(room, robot, 2f, new Vector3(0f, 0.3f, -2f)));
        }

        [Fact]
        public void The_three_rooms_fall_in_the_three_area_tiers()
        {
            FakeWorldGeometry corridor = FakeWorldGeometry.Corridor();
            FakeWorldGeometry livingRoom = FakeWorldGeometry.LivingRoom();
            FakeWorldGeometry street = FakeWorldGeometry.Street();

            Assert.Equal(9.6f, corridor.PlayableArea, 2);
            Assert.Equal(9.6f, corridor.DetectedFloorArea, 2);

            // 4,8 × 5,2 m moins le canapé (2 m²) et la table (0,96 m²).
            Assert.Equal(22f, livingRoom.PlayableArea, 2);
            Assert.InRange(livingRoom.PlayableArea, 20f, 100f);

            // 8 × 24 m moins trois voitures de 1,8 × 4,4 m.
            Assert.Equal(168.24f, street.PlayableArea, 2);
            Assert.True(street.PlayableArea > 100f);
        }

        [Fact]
        public void Rooms_with_walls_stop_rays_and_the_street_does_not()
        {
            var eye = new Vector3(0f, 1.6f, 0f);

            Assert.True(FakeWorldGeometry.Corridor().Raycast(eye, Vector3.UnitX, 50f, out var hit));
            Assert.Equal(0.6f, hit.Distance, 4);
            Assert.True(FakeWorldGeometry.LivingRoom().Raycast(eye, -Vector3.UnitZ, 50f, out hit));
            Assert.Equal(2.6f, hit.Distance, 4);
            Assert.False(FakeWorldGeometry.Street().Raycast(eye, Vector3.UnitZ, 50f, out _));
        }
    }
}
