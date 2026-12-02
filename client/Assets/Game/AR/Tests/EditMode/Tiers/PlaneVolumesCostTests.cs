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
    /// Coût d'écriture des volumes du niveau C (issue #16) : nombre de plans par voxel rangé par
    /// bloc, bloc courant en cache côté propriétaires et côté grille, rien d'alloué une fois les
    /// réserves à leur taille. Garde-fous en opérations et en octets, pas en temps. Sans Unity.
    /// </summary>
    public sealed class PlaneVolumesCostTests
    {
        static readonly Vector3 Camera = new Vector3(0f, 1.6f, 0f);

        [Test]
        public void TheOwnersTableIsSearchedOncePerBlockRunNotOncePerVoxel()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            var grid = new OccupancyGrid();
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            Assert.Greater(volumes.VoxelCount, 35_000);
            Assert.LessOrEqual(volumes.BlockLookups, volumes.VoxelCount / 8, "les voxels d'un plan se suivent : leur bloc reste en cache");
            grid.Publish();
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void ABlockWrittenAgainRightAfterAPublicationIsPublishedAgain()
        {
            // SetFull ne note un bloc changé qu'une fois par suite de voxels du même bloc : la
            // publication doit remettre cette mémoire à zéro.
            var grid = new OccupancyGrid();
            var a = new Vector3(0.05f, 0.05f, 0.05f);
            var b = new Vector3(0.15f, 0.05f, 0.05f);
            Assert.IsTrue(grid.SetFull(a, true));
            Assert.IsTrue(grid.Publish());
            Assert.IsTrue(grid.SetFull(b, true));
            Assert.IsTrue(grid.Publish(), "le bloc a encore changé");
            Assert.IsTrue(grid.Snapshot.IsOccupied(b));
            Assert.IsTrue(grid.SetFull(a, false));
            Assert.IsTrue(grid.SetFull(b, false));
            Assert.IsTrue(grid.Publish());
            Assert.IsFalse(grid.Snapshot.IsOccupied(a));
            Assert.AreEqual(0, grid.BlockCount, "bloc vidé rendu");
        }

        [Test]
        public void ComputingEverythingAgainAllocatesNothing()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            long allocated = long.MaxValue;
            for (int run = 0; run < 6; run++)
            {
                // Plusieurs passages : la compilation à la volée et les listes des plans, prêtées
                // dans un autre ordre, peuvent allouer aux premiers.
                long before = GC.GetAllocatedBytesForCurrentThread();
                grid.ReplaceAll(null);
                volumes.Clear();
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                grid.Publish();
                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            Assert.AreEqual(0L, allocated, "blocs, propriétaires et listes de voxels réutilisés");
        }

        [Test]
        public void BlocksEmptiedOfAllPlanesServeElsewhere()
        {
            // La pièce, plus rien, puis la pièce six blocs plus loin (dans le rayon de conservation) : les blocs vidés sont rendus à la
            // réserve et servent aux nouveaux, au lieu de rester dans la table.
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            var far = new Vector3(9.6f, 0f, 0f);
            VerticalPlane[] farV = vertical.ConvertAll(p => VerticalPlane.FromBoundary(p.Normal, Array.ConvertAll(p.Boundary, b => b + far))).ToArray();
            HorizontalPlane[] farH = horizontal.ConvertAll(p => HorizontalPlane.FromBoundary(p.Height, Array.ConvertAll(p.Boundary, b => b + new Vector2(far.X, 0f)))).ToArray();
            var none = new List<VerticalPlane>();
            long allocated = long.MaxValue;
            for (int run = 0; run < 3; run++)
            {
                var grid = new OccupancyGrid();
                var volumes = new PlaneVolumes(new PlaneVoxelizer());
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                volumes.Update(none, horizontal.GetRange(0, 1), Camera, grid, out _);
                Assert.AreEqual(0, volumes.VoxelCount);
                grid.Publish();
                long before = GC.GetAllocatedBytesForCurrentThread();
                volumes.Update(farV, farH, Camera, grid, out _);
                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
                grid.Publish();
                PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, new List<VerticalPlane>(farV), new List<HorizontalPlane>(farH));
            }

            Assert.AreEqual(0L, allocated, "blocs de propriétaires repris de la réserve");
        }

        [Test]
        public void TheForcedUpdateAllocatesNothing()
        {
            // Issue #531, comme le banc tools/perf : depuis une grille complète, tous les plans
            // reçoivent un contour neuf avant chaque tâche ; aucune ne finit et la 9ᵉ va au bout.
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            var sets = new (VerticalPlane[] V, HorizontalPlane[] H)[PlaneVolumes.MaxIncompleteUpdates + 1];
            for (int g = 0; g < sets.Length; g++)
            {
                sets[g] = (vertical.ConvertAll(p => VerticalPlane.FromBoundary(p.Normal, (Vector3[])p.Boundary.Clone())).ToArray(),
                    horizontal.ConvertAll(p => HorizontalPlane.FromBoundary(p.Height, (Vector2[])p.Boundary.Clone())).ToArray());
            }

            long allocated = long.MaxValue;
            for (int run = 0; run < 3; run++)
            {
                // Chaque passage repart d'objets neufs, comme le banc ; le premier compile.
                var grid = new OccupancyGrid();
                var volumes = new PlaneVolumes(new PlaneVoxelizer());
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                grid.Publish();
                volumes.OperationBudget = 2_000;
                int updates = 0;
                long last;
                do
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    volumes.Update(sets[updates].V, sets[updates].H, Camera, grid, out _);
                    last = GC.GetAllocatedBytesForCurrentThread() - before;
                    grid.Publish();
                    updates++;
                }
                while (!volumes.Complete);

                Assert.AreEqual(PlaneVolumes.MaxIncompleteUpdates + 1, updates, "mise à jour forcée");
                PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
                allocated = Math.Min(allocated, last);
            }

            Assert.AreEqual(0L, allocated, "anciens volumes rendus d'abord, leurs listes reprises par les nouveaux");
        }
    }
}
