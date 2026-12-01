using System;
using System.Numerics;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests
{
    public class FakeWorldGeometryTests
    {
        private static readonly Vector3 Eye = new Vector3(0f, 1f, 0f);

        /// <summary>Sol nu de 6 × 6 m centré sur l'origine.</summary>
        private static FakeWorldGeometry Room()
        {
            return new FakeWorldGeometry(-3f, -3f, 3f, 3f);
        }

        private static int AddSlab(FakeWorldGeometry world, float minX, float maxX, float height = 2.5f, float minZ = -3f, float maxZ = 3f)
        {
            return world.AddBox(new Vector3(minX, 0f, minZ), new Vector3(maxX, height, maxZ));
        }

        [Fact]
        public void Raycast_hits_a_wall_at_the_right_distance()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 2f, 2.2f);

            Assert.True(world.Raycast(Eye, Vector3.UnitX, 10f, out var hit));
            Assert.Equal(2f, hit.Distance, 4);
            Assert.True(Vector3.Distance(new Vector3(2f, 1f, 0f), hit.Point) < 1e-4f);
        }

        [Fact]
        public void Raycast_misses_in_the_void_and_respects_max_distance()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 2f, 2.2f);

            Assert.False(world.Raycast(Eye, -Vector3.UnitX, 100f, out _));
            Assert.False(world.Raycast(Eye, Vector3.UnitY, float.PositiveInfinity, out _));
            Assert.False(world.Raycast(Eye, Vector3.UnitX, 1.9f, out _));
            Assert.True(world.Raycast(Eye, Vector3.UnitX, 2.1f, out _));
        }

        [Fact]
        public void Raycast_returns_the_nearest_of_several_obstacles()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 2f, 2.2f);
            AddSlab(world, 1f, 1.2f);

            Assert.True(world.Raycast(Eye, Vector3.UnitX, 10f, out var hit));
            Assert.Equal(1f, hit.Distance, 4);
            Assert.True(world.Raycast(new Vector3(1.1f, 1f, 0f), Vector3.UnitX, 10f, out var inside));
            Assert.Equal(0f, inside.Distance);
        }

        [Fact]
        public void Raycast_stops_on_the_floor_but_only_inside_the_rectangle()
        {
            FakeWorldGeometry world = Room();
            Vector3 down = Vector3.Normalize(new Vector3(1f, -1f, 0f));

            Assert.True(world.Raycast(new Vector3(0f, 1.6f, 0f), -Vector3.UnitY, 5f, out var hit));
            Assert.Equal(1.6f, hit.Distance, 4);
            Assert.False(world.Raycast(new Vector3(0f, 1.6f, 0f), -Vector3.UnitY, 1.5f, out _));
            Assert.True(world.Raycast(Eye, down, 5f, out _));
            Assert.False(world.Raycast(new Vector3(2.5f, 1f, 0f), down, 5f, out _));
        }

        [Fact]
        public void Line_is_cut_by_a_wall()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 1f, 1.2f);

            Assert.False(world.IsLineClear(Eye, new Vector3(2f, 1f, 0f)));
            Assert.False(world.IsLineClear(new Vector3(2f, 1f, 0f), Eye));
            Assert.True(world.IsLineClear(Eye, new Vector3(-2f, 1f, 0f)));
            Assert.True(world.IsLineClear(Eye, new Vector3(0.5f, 0f, 2f)));
        }

        [Fact]
        public void Line_is_clear_over_a_low_sofa_when_both_ends_are_higher()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 1f, 1.9f, height: 0.8f);

            Assert.True(world.IsLineClear(new Vector3(0f, 1.2f, 0f), new Vector3(2.8f, 1.2f, 0f)));
            Assert.False(world.IsLineClear(new Vector3(0f, 0.5f, 0f), new Vector3(2.8f, 0.5f, 0f)));
            Assert.False(world.IsLineClear(new Vector3(0f, 1.6f, 0f), new Vector3(2.8f, 0.2f, 0f)));
        }

        [Theory]
        [InlineData(0.05f, 0.15f, true)]
        [InlineData(0.25f, 0.35f, false)]
        [InlineData(2.85f, 2.95f, true)]
        [InlineData(2.65f, 2.75f, false)]
        public void Line_ignores_the_first_and_last_20_cm(float minX, float maxX, bool expected)
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, minX, maxX);

            Assert.Equal(expected, world.IsLineClear(Eye, new Vector3(3f, 1f, 0f)));
            Assert.Equal(expected, world.IsLineClear(new Vector3(3f, 1f, 0f), Eye));
        }

        [Fact]
        public void Line_shorter_than_both_margins_is_always_clear()
        {
            FakeWorldGeometry world = Room();
            AddSlab(world, 0.1f, 0.3f);

            Assert.True(world.IsLineClear(Eye, new Vector3(0.4f, 1f, 0f)));
            Assert.False(world.IsLineClear(Eye, new Vector3(0.5f, 1f, 0f)));
            Assert.True(world.IsOccupied(new Vector3(0.2f, 1f, 0f)));
        }

        [Fact]
        public void Custom_margin_is_used()
        {
            var world = new FakeWorldGeometry(-3f, -3f, 3f, 3f, lineEndMargin: 0.5f);
            AddSlab(world, 0.25f, 0.35f);

            Assert.Equal(0.5f, world.LineEndMargin);
            Assert.True(world.IsLineClear(Eye, new Vector3(3f, 1f, 0f)));
        }

        [Fact]
        public void Invalid_sizes_are_rejected()
        {
            Assert.Throws<ArgumentException>(() => new FakeWorldGeometry(0f, 0f, 0f, 1f));
            Assert.Throws<ArgumentException>(() => new FakeWorldGeometry(0f, 0f, 1f, 1f, navCellSize: 0f));
            Assert.Throws<ArgumentException>(() => Room().AddBox(Vector3.One, Vector3.One));
        }
    }
}
