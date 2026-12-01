using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Section 4 (« IA des robots »), annexe E (« Point d'apparition »), annexe A (vol de l'Éclaireur).</summary>
    public class SpawnPlacerTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static readonly Vector3 Camera = new Vector3(0f, 1.4f, 0f);

        private readonly TestGeometry _geometry = new TestGeometry();
        private readonly List<RobotPlacement> _placed = new List<RobotPlacement>();
        private readonly List<EncounterRobot> _unplaced = new List<EncounterRobot>();

        private static List<EncounterRobot> Group(params RobotType[] types)
        {
            return types.Select((type, i) => new EncounterRobot { RobotId = (uint)(i + 1), Type = type }).ToList();
        }

        private static Vector3 At(float x, float z = 0f) => new Vector3(x, 0f, z);

        private void Place(List<EncounterRobot> robots, uint seed = 1)
        {
            SpawnPlacer.Place(Config, robots, Camera, _geometry, new TestRandom(seed), _placed, _unplaced);
        }

        [Fact]
        public void Query_uses_three_metres_and_half_a_metre_of_clearance_out_of_sight_first()
        {
            Place(Group(RobotType.Soldier, RobotType.Soldier));

            SpawnQuery query = Assert.Single(_geometry.Queries);
            Assert.Equal(Camera, query.Around);
            Assert.Equal(3f, query.MinDistance);
            Assert.Equal(0.5f, query.ObstacleClearance);
            Assert.True(query.PreferOutOfSight);
            Assert.True(query.MaxDistance >= 1000f);
            Assert.True(query.MaxResults >= 2);
        }

        [Fact]
        public void Each_robot_gets_its_own_point()
        {
            _geometry.SpawnPoints.AddRange(new[] { At(5f), At(5f), At(5.1f), At(0f, 6f), At(-7f) });

            Place(Group(RobotType.Soldier, RobotType.Brute, RobotType.Marksman));

            Assert.Empty(_unplaced);
            Assert.Equal(new uint[] { 1, 2, 3 }, _placed.Select(p => p.RobotId));
            Assert.Equal(new[] { RobotType.Soldier, RobotType.Brute, RobotType.Marksman }, _placed.Select(p => p.Type));
            Assert.Equal(new[] { At(5f), At(0f, 6f), At(-7f) }, _placed.Select(p => p.Position));
        }

        [Theory]
        [InlineData(2.9f, false, false)] // à moins de 3 m : refusé même caché
        [InlineData(3f, false, true)]
        [InlineData(3.5f, false, true)]
        [InlineData(3.5f, true, false)] // visible à moins de 4 m
        [InlineData(4f, true, false)] // « à plus de 4 m »
        [InlineData(4.1f, true, true)]
        public void Distance_rules(float distance, bool visible, bool accepted)
        {
            _geometry.SpawnPoints.Add(At(distance));
            _geometry.LineClear = (a, b) => visible;

            Place(Group(RobotType.Soldier));

            Assert.Equal(accepted, _placed.Count == 1);
            Assert.Equal(!accepted, _unplaced.Count == 1);
        }

        [Fact]
        public void Line_of_sight_is_checked_from_the_muzzle_to_the_camera()
        {
            _geometry.SpawnPoints.Add(At(6f));
            var lines = new List<(Vector3 From, Vector3 To)>();
            _geometry.LineClear = (a, b) =>
            {
                lines.Add((a, b));
                return true;
            };

            Place(Group(RobotType.Soldier));

            Assert.Equal((new Vector3(6f, 1.3f, 0f), Camera), Assert.Single(lines));
        }

        [Fact]
        public void A_hidden_point_is_preferred_to_a_visible_one()
        {
            _geometry.SpawnPoints.AddRange(new[] { At(6f), At(0f, 5f) });
            _geometry.LineClear = (a, b) => a.X > 1f;

            Place(Group(RobotType.Soldier, RobotType.Soldier));

            Assert.Equal(new[] { At(0f, 5f), At(6f) }, _placed.Select(p => p.Position));
        }

        [Fact]
        public void A_small_room_places_fewer_robots_and_none_badly()
        {
            // Deux points valides seulement : un caché à 3,2 m, un visible à 4,5 m. Les autres sont trop près.
            _geometry.SpawnPoints.AddRange(new[] { At(3.5f), At(3.2f, 0.1f), At(-3.9f), At(0f, 4.5f), At(0f, -2f) });
            _geometry.LineClear = (a, b) => a.X != 3.2f;

            Place(Group(RobotType.Soldier, RobotType.Scout, RobotType.Soldier, RobotType.Scout, RobotType.Brute));

            Assert.Equal(new uint[] { 1, 2 }, _placed.Select(p => p.RobotId));
            Assert.Equal(new uint[] { 3, 4, 5 }, _unplaced.Select(r => r.RobotId));
            Assert.Equal(At(3.2f, 0.1f), _placed[0].Position);
            Assert.Equal(4.5f, _placed[1].Position.Z);
        }

        [Fact]
        public void No_point_means_no_robot()
        {
            Place(Group(RobotType.Soldier, RobotType.Scout));

            Assert.Empty(_placed);
            Assert.Equal(2, _unplaced.Count);
        }

        [Fact]
        public void Scout_flies_between_one_and_a_half_and_two_and_a_half_metres()
        {
            var heights = new List<float>();
            for (uint seed = 0; seed < 500; seed++)
            {
                _placed.Clear();
                _geometry.SpawnPoints.Clear();
                _geometry.SpawnPoints.AddRange(new[] { At(5f), At(-5f) });
                Place(Group(RobotType.Scout, RobotType.Soldier), seed);

                Assert.InRange(_placed[0].Position.Y, 1.5f, 2.5f);
                Assert.Equal(0f, _placed[1].Position.Y);
                heights.Add(_placed[0].Position.Y);
            }

            Assert.True(heights.Min() < 1.6f && heights.Max() > 2.4f);
        }

        [Fact]
        public void Unwalkable_or_occupied_points_are_refused()
        {
            _geometry.SpawnPoints.AddRange(new[] { At(5f), At(-5f), At(0f, 5f) });
            _geometry.Walkable = p => p.X != 5f;
            _geometry.Occupied = p => p.X == -5f && p.Y >= 1.5f;

            Place(Group(RobotType.Scout, RobotType.Soldier, RobotType.Soldier));

            // Le point en x = 5 n'est pas praticable ; l'espace de vol est occupé au-dessus de x = −5.
            Assert.Equal(0f, _placed[0].Position.X);
            Assert.Equal(5f, _placed[0].Position.Z);
            Assert.Equal(At(-5f), _placed[1].Position);
            Assert.Equal(3u, Assert.Single(_unplaced).RobotId);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            List<EncounterRobot> robots = Group(RobotType.Soldier);
            var random = new TestRandom(1);
            Assert.Throws<ArgumentNullException>(() => SpawnPlacer.Place(null!, robots, Camera, _geometry, random, _placed, _unplaced));
            Assert.Throws<ArgumentNullException>(() => SpawnPlacer.Place(Config, null!, Camera, _geometry, random, _placed, _unplaced));
            Assert.Throws<ArgumentNullException>(() => SpawnPlacer.Place(Config, robots, Camera, null!, random, _placed, _unplaced));
            Assert.Throws<ArgumentNullException>(() => SpawnPlacer.Place(Config, robots, Camera, _geometry, null!, _placed, _unplaced));
            Assert.Throws<ArgumentNullException>(() => SpawnPlacer.Place(Config, robots, Camera, _geometry, random, null!, _unplaced));
            Assert.Throws<ArgumentNullException>(() => SpawnPlacer.Place(Config, robots, Camera, _geometry, random, _placed, null!));
        }
    }
}
