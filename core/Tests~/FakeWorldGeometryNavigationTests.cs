using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests
{
    public class FakeWorldGeometryNavigationTests
    {
        /// <summary>Sol nu de 6 × 6 m centré sur l'origine, joueur à gauche.</summary>
        private static FakeWorldGeometry Room()
        {
            return new FakeWorldGeometry(-3f, -3f, 3f, 3f) { PlayerPosition = new Vector3(-1.5f, 1.6f, 0f) };
        }

        private static int AddSlab(FakeWorldGeometry world, float minX, float maxX, float height = 2.5f, float minZ = -3f, float maxZ = 3f)
        {
            return world.AddBox(new Vector3(minX, 0f, minZ), new Vector3(maxX, height, maxZ));
        }

        [Fact]
        public void Walkable_cells_follow_the_floor_and_the_grid_aligned_on_the_origin()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 0.2f, 0.4f, minZ: -0.4f, maxZ: -0.2f);

            Assert.Equal(0.2f, world.NavCellSize);
            Assert.False(world.IsWalkable(new Vector3(0.3f, 0f, -0.3f)));
            Assert.True(world.IsWalkable(new Vector3(0.19f, 0f, -0.3f)));
            Assert.True(world.IsWalkable(new Vector3(0.41f, 0f, -0.3f)));
            Assert.True(world.IsWalkable(new Vector3(0.3f, 0f, -0.19f)));
            Assert.True(world.IsWalkable(new Vector3(0.3f, 0f, -0.41f)));
            Assert.True(world.IsWalkable(new Vector3(-2.99f, 5f, 2.99f)));
            Assert.False(world.IsWalkable(new Vector3(-3.01f, 0f, 0f)));
            Assert.False(world.IsWalkable(new Vector3(0f, 0f, 3.01f)));
        }

        [Theory]
        [InlineData(0f, 0.15f, true)]
        [InlineData(1.85f, 2.4f, true)]
        [InlineData(0f, 0.3f, false)]
        [InlineData(1f, 1.2f, false)]
        [InlineData(1.7f, 2.4f, false)]
        public void A_cell_is_free_when_nothing_fills_the_slice_from_20_cm_to_1_80_m(float minY, float maxY, bool walkable)
        {
            FakeWorldGeometry world = Room();
            world.AddBox(new Vector3(1f, minY, 1f), new Vector3(1.2f, maxY, 1.2f));

            Assert.Equal(0.2f, world.NavSliceMin);
            Assert.Equal(1.8f, world.NavSliceMax);
            Assert.Equal(walkable, world.IsWalkable(new Vector3(1.1f, 0f, 1.1f)));
            Assert.True(world.IsOccupied(new Vector3(1.1f, (minY + maxY) / 2f, 1.1f)));
        }

        [Fact]
        public void Playable_area_is_the_free_floor_connected_to_the_player()
        {
            FakeWorldGeometry world = Room();
            Assert.Equal(36f, world.PlayableArea, 2);
            Assert.Equal(36f, world.DetectedFloorArea, 2);

            // Un mur de part en part : la moitié droite est fermée, elle ne compte plus.
            AddSlab(world, 0f, 0.2f);
            Assert.Equal(18f, world.PlayableArea, 2);

            world.PlayerPosition = new Vector3(1.5f, 1.6f, 0f);
            Assert.Equal(16.8f, world.PlayableArea, 2);

            world.PlayerPosition = new Vector3(0.1f, 1.6f, 0f);
            Assert.Equal(0f, world.PlayableArea);
        }

        [Fact]
        public void A_followed_pose_moves_the_playable_area_and_the_spawn_zone_with_the_player()
        {
            // Cloison pleine en x = 0 : 3 × 6 m à gauche (moins la cloison), 2 × 6 m à droite d'une seconde cloison.
            var pose = new FakePlayerPose(new Vector3(-1.5f, 1.6f, 0f));
            var world = new FakeWorldGeometry(-3f, -3f, 3f, 3f, pose: pose);
            AddSlab(world, -0.2f, 0f);
            AddSlab(world, 0.8f, 1f);
            Assert.Equal(pose.Position, world.PlayerPosition);
            Assert.Equal(2.8f * 6f, world.PlayableArea, 3);

            // Le joueur passe dans la zone de droite : rien à dire à la géométrie, elle suit sa pose.
            pose.Position = new Vector3(2f, 1.6f, 0f);
            Assert.Equal(2f * 6f, world.PlayableArea, 3);
            var spawns = new List<Vector3>();
            world.FindSpawnPoints(new SpawnQuery(pose.Position, 0f, 30f, 0f, false, 4096), spawns);
            Assert.NotEmpty(spawns);
            Assert.All(spawns, point => Assert.True(point.X > 1f));

            // Posée à la main, la position ne suit plus la pose ; Follow la reprend.
            world.PlayerPosition = new Vector3(-1.5f, 1.6f, 0f);
            pose.Position = new Vector3(2.5f, 1.6f, 1f);
            Assert.Equal(2.8f * 6f, world.PlayableArea, 3);
            world.Follow(pose);
            Assert.Equal(pose.Position, world.PlayerPosition);
            Assert.Equal(2f * 6f, world.PlayableArea, 3);
            Assert.Throws<ArgumentNullException>(() => world.Follow(null!));
        }

        [Fact]
        public void Cells_touching_only_by_a_corner_are_not_connected()
        {
            var world = new FakeWorldGeometry(0f, 0f, 0.4f, 0.4f) { PlayerPosition = new Vector3(0.1f, 0f, 0.1f) };
            world.AddBox(new Vector3(0.2f, 0f, 0f), new Vector3(0.4f, 1f, 0.2f));
            world.AddBox(new Vector3(0f, 0f, 0.2f), new Vector3(0.2f, 1f, 0.4f));

            Assert.Equal(0.04f, world.PlayableArea, 4);
        }

        [Fact]
        public void An_obstacle_added_then_removed_changes_every_query()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 0f, 0.2f, maxZ: -0.4f);
            AddSlab(world, 0f, 0.2f, minZ: 0.4f);
            var left = new Vector3(-1f, 1f, 0f);
            var right = new Vector3(1f, 1f, 0f);
            var doorway = new Vector3(0.1f, 1f, 0f);

            void AssertDoor(bool open)
            {
                Assert.Equal(!open, world.Raycast(left, Vector3.UnitX, 3f, out var hit));
                Assert.Equal(open ? 0f : 1f, hit.Distance, 4);
                Assert.Equal(open, world.IsLineClear(left, right));
                Assert.Equal(open, world.IsWalkable(doorway));
                Assert.Equal(!open, world.IsOccupied(doorway));
                Assert.Equal(open ? 34.96f : 18f, world.PlayableArea, 2);
            }

            AssertDoor(open: true);
            int door = AddSlab(world, 0f, 0.2f, minZ: -0.4f, maxZ: 0.4f);
            AssertDoor(open: false);
            Assert.True(world.RemoveBox(door));
            AssertDoor(open: true);
            Assert.False(world.RemoveBox(door));
        }
    }
}
