using System.Numerics;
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
