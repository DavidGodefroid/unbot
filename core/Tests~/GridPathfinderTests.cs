using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Navigation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests
{
    public class GridPathfinderTests
    {
        private const float Cell = 0.2f;

        private static Vector3 Center(int i, int j)
        {
            return new Vector3((i + 0.5f) * Cell, 0f, (j + 0.5f) * Cell);
        }

        private static (int I, int J) CellOf(Vector3 p)
        {
            return ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Z / Cell));
        }

        private static FakeWorldGeometry Room()
        {
            return new FakeWorldGeometry(-3f, -3f, 3f, 3f);
        }

        private static void Block(FakeWorldGeometry world, int i0, int j0, int i1, int j1)
        {
            world.AddBox(new Vector3(i0 * Cell, 0f, j0 * Cell), new Vector3((i1 + 1) * Cell, 2.5f, (j1 + 1) * Cell));
        }

        private static List<Vector3> Find(FakeWorldGeometry world, (int I, int J) from, (int I, int J) to, bool expected = true, GridPathfinder? finder = null)
        {
            var path = new List<Vector3> { Vector3.One };
            finder ??= new GridPathfinder(5000, 15f);

            Assert.Equal(expected, finder.FindPath(world, Center(from.I, from.J), Center(to.I, to.J), path));

            if (!expected)
            {
                Assert.Empty(path);
                return path;
            }

            // Centres de cases libres, voisines deux à deux, sans jamais couper un coin.
            Assert.Equal(from, CellOf(path[0]));
            Assert.Equal(to, CellOf(path[^1]));
            for (int n = 0; n < path.Count; n++)
            {
                (int i, int j) = CellOf(path[n]);
                Assert.True(Vector3.Distance(Center(i, j), path[n]) < 1e-5f);
                Assert.True(n == 0 || world.IsWalkable(path[n]));
                if (n > 0)
                {
                    (int pi, int pj) = CellOf(path[n - 1]);
                    Assert.Equal(1, Math.Max(Math.Abs(i - pi), Math.Abs(j - pj)));
                    bool diagonal = i != pi && j != pj;
                    Assert.True(!diagonal || (world.IsWalkable(Center(i, pj)) && world.IsWalkable(Center(pi, j))), $"Coin coupé entre {path[n - 1]} et {path[n]}");
                }
            }

            return path;
        }

        [Fact]
        public void Path_is_straight_on_open_ground()
        {
            List<Vector3> path = Find(Room(), (-11, 0), (9, 0));

            Assert.Equal(21, path.Count);
            Assert.All(path, p => Assert.Equal(0.1f, p.Z, 5));

            Assert.Equal(6, Find(Room(), (0, 0), (5, 5)).Count);
            Assert.Equal(9, Find(Room(), (0, 0), (-8, 3)).Count);
            Assert.Equal(Center(2, 2), Assert.Single(Find(Room(), (2, 2), (2, 2))));
        }

        [Fact]
        public void Path_goes_around_a_wall_by_the_shortest_way()
        {
            FakeWorldGeometry world = Room();
            Block(world, 0, -15, 0, 4);

            List<Vector3> path = Find(world, (-6, -5), (5, -5));

            // 5 diagonales et 5 pas droits jusqu'au bout du mur, 2 pas pour le doubler, puis 4 et 6.
            Assert.Equal(23, path.Count);
            Assert.Contains(Center(0, 5), path);
        }

        [Fact]
        public void Path_never_cuts_a_corner()
        {
            FakeWorldGeometry world = Room();
            Block(world, 0, 0, 0, 0);

            Assert.Equal(new[] { Center(0, 1), Center(1, 1), Center(1, 0) }, Find(world, (0, 1), (1, 0)));

            // Deux obstacles qui se touchent par un coin : la diagonale entre eux est fermée.
            Block(world, 1, 1, 1, 1);
            Assert.True(Find(world, (0, 1), (1, 0)).Count > 3);
        }

        [Fact]
        public void Search_fails_cleanly_when_the_goal_is_walled_in_or_blocked()
        {
            FakeWorldGeometry world = Room();
            Block(world, 4, -1, 4, 1);
            Block(world, 6, -1, 6, 1);
            Block(world, 5, -1, 5, -1);
            Block(world, 5, 1, 5, 1);
            var finder = new GridPathfinder(5000, 15f);

            Find(world, (-5, 0), (5, 0), expected: false, finder);
            Assert.InRange(finder.LastExploredNodes, 1, 900);
            Find(world, (-5, 0), (4, 0), expected: false, finder);
            Assert.Equal(0, finder.LastExploredNodes);
            Find(world, (-5, 0), (40, 0), expected: false, finder);

            // Un robot posé sur une case pleine peut en sortir.
            Assert.Equal(3, Find(world, (4, 0), (2, 0), finder: finder).Count);
        }

        [Fact]
        public void Search_is_deterministic()
        {
            FakeWorldGeometry world = FakeWorldGeometry.LivingRoom();
            var finder = new GridPathfinder(5000, 15f);

            List<Vector3> first = Find(world, (0, -10), (8, 9), finder: finder);
            Find(world, (-10, -10), (10, 5), finder: finder);
            int explored = finder.LastExploredNodes;

            Assert.Equal(first, Find(world, (0, -10), (8, 9), finder: finder));
            Assert.Equal(first, Find(world, (0, -10), (8, 9)));
            Find(world, (-10, -10), (10, 5), finder: finder);
            Assert.Equal(explored, finder.LastExploredNodes);
        }

        [Fact]
        public void Exploration_bound_is_respected()
        {
            FakeWorldGeometry world = Room();
            Block(world, 0, -15, 0, 4);
            var small = new GridPathfinder(40, 15f);
            var large = new GridPathfinder(5000, 15f);

            Find(world, (-6, -5), (5, -5), expected: false, small);
            Assert.Equal(40, small.LastExploredNodes);
            Find(world, (-6, -5), (5, -5), finder: large);
            Assert.InRange(large.LastExploredNodes, 41, 5000);
            Assert.Equal(21, Find(world, (-14, 10), (-14, -10), finder: small).Count);
        }

        [Fact]
        public void Radius_bounds_both_the_goal_and_the_detour()
        {
            FakeWorldGeometry world = Room();
            var finder = new GridPathfinder(5000, 2f);

            Assert.Equal(11, Find(world, (0, 0), (10, 0), finder: finder).Count);
            Find(world, (0, 0), (11, 0), expected: false, finder);
            Find(world, (0, 0), (8, 8), expected: false, finder);

            // Le seul passage est à plus de 2 m du départ.
            Block(world, 2, -15, 2, 11);
            Find(world, (0, 0), (5, 0), expected: false, finder);
            Assert.True(Find(world, (0, 0), (5, 0)).Count > 6);
        }

        [Fact]
        public void Only_walkability_and_cell_size_are_queried()
        {
            var world = new WalkableOnly(0.5f, (i, j) => j != 2 || i > 3);
            var path = new List<Vector3>();
            var finder = new GridPathfinder(5000, 15f);

            Assert.True(finder.FindPath(world, new Vector3(0.25f, 0f, 0.25f), new Vector3(0.25f, 0f, 2.25f), path));
            Assert.Equal(new Vector3(0.25f, 0f, 0.25f), path[0]);
            Assert.Equal(new Vector3(0.25f, 0f, 2.25f), path[^1]);
            Assert.Contains(new Vector3(2.25f, 0f, 1.25f), path);
            Assert.InRange(world.Calls, 1, 61 * 61);

            // Changer de taille de case entre deux appels reste correct.
            Assert.Equal(21, Find(Room(), (-11, 0), (9, 0), finder: finder).Count);
        }

        [Theory]
        [InlineData(13107.3f)]
        [InlineData(-13107.3f)]
        [InlineData(1e12f)]
        [InlineData(float.MaxValue)]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        public void Far_or_non_finite_positions_fail_without_throwing(float value)
        {
            FakeWorldGeometry world = Room();
            var finder = new GridPathfinder(5000, 15f);
            var near = new Vector3(0.1f, 0f, 0.1f);
            var path = new List<Vector3> { Vector3.One };

            foreach (Vector3 far in new[] { new Vector3(value, 0f, 0.1f), new Vector3(0.1f, 0f, value), new Vector3(value, 0f, value) })
            {
                Assert.False(finder.FindPath(world, near, far, path));
                Assert.Empty(path);
                Assert.False(finder.FindPath(world, far, near, path));
                Assert.False(finder.FindPath(world, far, far, path));
                Assert.Equal(0, finder.LastExploredNodes);
            }

            // La hauteur ne compte pas, et l'instance reste utilisable.
            Assert.True(finder.FindPath(world, near, new Vector3(1.1f, float.NaN, 0.1f), path));
            Assert.Equal(6, path.Count);
        }

        [Fact]
        public void Invalid_bounds_are_rejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new GridPathfinder(0, 15f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GridPathfinder(100, 0f));
        }

        /// <summary>Monde qui ne répond qu'aux deux questions permises au A*.</summary>
        private sealed class WalkableOnly : IWorldGeometry
        {
            private readonly Func<int, int, bool> _walkable;

            public WalkableOnly(float cellSize, Func<int, int, bool> walkable)
            {
                NavCellSize = cellSize;
                _walkable = walkable;
            }

            public int Calls { get; private set; }

            public float NavCellSize { get; }

            public float PlayableArea => throw new NotSupportedException();

            public float DetectedFloorArea => throw new NotSupportedException();

            public bool IsWalkable(Vector3 position)
            {
                Calls++;
                return _walkable((int)MathF.Floor(position.X / NavCellSize), (int)MathF.Floor(position.Z / NavCellSize));
            }

            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit) => throw new NotSupportedException();

            public bool IsLineClear(Vector3 a, Vector3 b) => throw new NotSupportedException();

            public bool IsOccupied(Vector3 position) => throw new NotSupportedException();

            public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results) => throw new NotSupportedException();

            public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => throw new NotSupportedException();
        }
    }
}
