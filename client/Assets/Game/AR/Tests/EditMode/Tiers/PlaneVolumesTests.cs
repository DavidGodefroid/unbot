using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Coût du niveau C (spec, section 4 : grille mise à jour en moins de 4 ms par image) : un
    /// point par voxel, seuls les plans changés sont recalculés, rien n'est alloué par plan. Les
    /// bornes portent sur le nombre d'opérations, pas sur le temps. Sans Unity.
    /// </summary>
    public sealed class PlaneVolumesTests
    {
        static readonly Vector3 Camera = new Vector3(0f, 1.6f, 0f);

        /// <summary>Pièce de 15 × 15 m de la relecture : quatre murs, six cloisons obliques, le sol,
        /// huit tables et un lit.</summary>
        internal static void Room(List<VerticalPlane> vertical, List<HorizontalPlane> horizontal)
        {
            vertical.Add(VerticalPlane.Rectangle(new Vector3(-7.5f, 0f, -7.5f), new Vector3(7.5f, 0f, -7.5f), 0f, 2.5f, Vector3.UnitZ));
            vertical.Add(VerticalPlane.Rectangle(new Vector3(-7.5f, 0f, 7.5f), new Vector3(7.5f, 0f, 7.5f), 0f, 2.5f, -Vector3.UnitZ));
            vertical.Add(VerticalPlane.Rectangle(new Vector3(-7.5f, 0f, -7.5f), new Vector3(-7.5f, 0f, 7.5f), 0f, 2.5f, Vector3.UnitX));
            vertical.Add(VerticalPlane.Rectangle(new Vector3(7.5f, 0f, -7.5f), new Vector3(7.5f, 0f, 7.5f), 0f, 2.5f, -Vector3.UnitX));
            for (int n = 0; n < 6; n++)
            {
                float x = -6f + (2.4f * n);
                vertical.Add(VerticalPlane.Rectangle(new Vector3(x, 0f, -2f), new Vector3(x + 2f, 0f, 2f), 0f, 2f, Vector3.Normalize(new Vector3(-2f, 0f, 1f))));
            }

            horizontal.Add(Quad(0f, -7.5f, -7.5f, 7.5f, 7.5f));
            for (int n = 0; n < 8; n++)
            {
                float x = -6.5f + (1.6f * n);
                horizontal.Add(Quad(0.75f, x, 4f, x + 1f, 6f));
            }

            horizontal.Add(Quad(0.5f, -6f, -6.5f, -4f, -4f));
        }

        internal static HorizontalPlane Quad(float height, float minX, float minZ, float maxX, float maxZ)
        {
            return HorizontalPlane.FromBoundary(height, new[] { new Vector2(minX, minZ), new Vector2(maxX, minZ), new Vector2(maxX, maxZ), new Vector2(minX, maxZ) });
        }

        static HashSet<(int, int, int)> Voxels(List<Vector3> points)
        {
            var voxels = new HashSet<(int, int, int)>();
            foreach (Vector3 p in points)
            {
                voxels.Add(((int)MathF.Floor(p.X / 0.1f), (int)MathF.Floor(p.Y / 0.1f), (int)MathF.Floor(p.Z / 0.1f)));
            }

            return voxels;
        }

        /// <summary>La grille tenue plan par plan est exactement celle d'un calcul complet.</summary>
        internal static void AssertSameAsFullRecompute(OccupancySnapshot snapshot, List<VerticalPlane> vertical, List<HorizontalPlane> horizontal)
        {
            var points = new List<Vector3>();
            new PlaneVoxelizer().Voxelize(vertical, horizontal, Camera, points, out _);
            var full = new OccupancyGrid();
            full.ReplaceAll(points);
            full.Publish();
            for (float x = -7.95f; x < 8f; x += 0.1f)
            {
                for (float z = -7.95f; z < 8f; z += 0.1f)
                {
                    for (float y = -0.05f; y < 2.7f; y += 0.1f)
                    {
                        var p = new Vector3(x, y, z);
                        Assert.AreEqual(full.Snapshot.IsOccupied(p), snapshot.IsOccupied(p), $"voxel {p}");
                    }
                }
            }
        }

        [Test]
        public void EachPlaneGivesOnePointPerVoxelByWalkingVoxelIndices()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            Room(vertical, horizontal);
            var voxelizer = new PlaneVoxelizer();
            var points = new List<Vector3>();
            foreach (VerticalPlane wall in vertical)
            {
                points.Clear();
                voxelizer.ResetVisited();
                voxelizer.AddWall(wall, Camera, points);
                Assert.AreEqual(points.Count, Voxels(points).Count, "aucun voxel donné deux fois par un même plan");
                Assert.LessOrEqual(voxelizer.Visited, (points.Count * 5) / 4, "parcours des indices : à peine plus d'opérations que de voxels");
            }

            Assert.IsTrue(voxelizer.Voxelize(vertical, horizontal, Camera, points, out _));
            Assert.LessOrEqual(voxelizer.Visited, (points.Count * 5) / 4);
            Assert.Less(points.Count, 45_000, "15 × 15 m : de l'ordre de 40 000 voxels pleins");
        }

        [Test]
        public void VoxelizingAgainAllocatesNothing()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            Room(vertical, horizontal);
            var voxelizer = new PlaneVoxelizer();
            var points = new List<Vector3>();
            long allocated = long.MaxValue;
            for (int run = 0; run < 5; run++)
            {
                // Plusieurs passages : la compilation à la volée peut allouer aux premiers.
                long before = GC.GetAllocatedBytesForCurrentThread();
                voxelizer.Voxelize(vertical, horizontal, Camera, points, out _);
                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            Assert.AreEqual(0L, allocated, "aucune allocation par plan, liste de sortie déjà assez grande");
        }

        [Test]
        public void OnlyChangedPlanesAreRecomputedAndTheGridMatchesAFullRecompute()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            Room(vertical, horizontal);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            Assert.IsTrue(volumes.Update(vertical, horizontal, Camera, grid, out _));
            Assert.AreEqual(vertical.Count + horizontal.Count - 1, volumes.Recomputed, "tout au premier passage, sauf le sol");
            long first = volumes.Visited;
            grid.Publish();
            AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);

            Assert.IsTrue(volumes.Update(vertical, horizontal, Camera, grid, out _));
            Assert.AreEqual(0, volumes.Recomputed);
            Assert.AreEqual(0L, volumes.Visited, "rien n'a changé : aucune opération");
            Assert.IsFalse(grid.Publish(), "aucun bloc à recopier");

            // Une table agrandie (nouveau contour, comme PlaneSource), une cloison retirée.
            var removed = new List<Vector3>();
            var alone = new PlaneVoxelizer();
            alone.AddColumn(horizontal[3], 0f, Camera, removed);
            alone.AddWall(vertical[5], Camera, removed);
            horizontal[3] = Quad(0.75f, -3.3f, 4f, -2f, 6.5f);
            vertical.RemoveAt(5);
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            Assert.AreEqual(1, volumes.Recomputed);
            alone.ResetVisited();
            alone.AddColumn(horizontal[3], 0f, Camera, new List<Vector3>());
            Assert.AreEqual(alone.Visited + removed.Count, volumes.Visited, "le coût est celui de la table changée seule, plus un par voxel retiré (ancienne table, cloison)");
            Assert.Less(volumes.Visited - removed.Count, first / 10, "voxélisation : un dixième du premier passage");
            grid.Publish();
            AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void AVoxelSharedByTwoPlanesStaysFullUntilBothAreGone()
        {
            VerticalPlane a = VerticalPlane.Rectangle(new Vector3(-1f, 0f, 2f), new Vector3(1f, 0f, 2f), 0f, 2f, -Vector3.UnitZ);
            VerticalPlane b = VerticalPlane.Rectangle(new Vector3(0f, 0f, 2f), new Vector3(2f, 0f, 2f), 0f, 2f, -Vector3.UnitZ);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            var shared = new Vector3(0.55f, 1f, 2.05f);
            volumes.Update(new[] { a, b }, null, Camera, grid, out _);
            grid.Publish();
            Assert.IsTrue(grid.Snapshot.IsOccupied(shared));

            volumes.Update(new[] { b }, null, Camera, grid, out _);
            grid.Publish();
            Assert.IsTrue(grid.Snapshot.IsOccupied(shared), "b le remplit encore");
            Assert.IsFalse(grid.Snapshot.IsOccupied(new Vector3(-0.55f, 1f, 2.05f)), "a seul : vidé");

            volumes.Update(null, null, Camera, grid, out _);
            grid.Publish();
            Assert.IsFalse(grid.Snapshot.IsOccupied(shared));
            Assert.AreEqual(0, grid.BlockCount, "blocs vides rendus");
            Assert.AreEqual(0, volumes.VoxelCount);
        }

        [Test]
        public void AFloorMovingToAnotherVoxelLayerRecomputesTheVolumesStandingOnIt()
        {
            HorizontalPlane table = Quad(0.75f, 1f, 1f, 2f, 2f);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            volumes.Update(null, new[] { Quad(0.01f, -3f, -3f, 3f, 3f), table }, Camera, grid, out _);
            volumes.Update(null, new[] { Quad(0.02f, -3f, -3f, 3f, 3f), table }, Camera, grid, out _);
            Assert.AreEqual(0, volumes.Recomputed, "même couche de sol");
            volumes.Update(null, new[] { Quad(-0.05f, -3f, -3f, 3f, 3f), table }, Camera, grid, out _);
            Assert.AreEqual(1, volumes.Recomputed);
            grid.Publish();
            Assert.IsTrue(grid.Snapshot.IsOccupied(new Vector3(1.5f, -0.05f, 1.5f)), "jusqu'au nouveau sol");
        }
    }
}
