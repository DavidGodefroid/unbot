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
    /// Niveau C étalé sur plusieurs images (spec, section 4 : 4 ms par image ; issue #16) : un
    /// budget d'opérations par mise à jour, la grille finale identique voxel par voxel à un calcul
    /// complet, aucun volume retiré tant que la mise à jour est incomplète, aucun plan laissé de
    /// côté. Les garde-fous portent sur des nombres d'opérations et d'octets, pas sur le temps.
    /// </summary>
    public sealed class PlaneVolumesBudgetTests
    {
        static readonly Vector3 Camera = new Vector3(0f, 1.6f, 0f);

        static (List<VerticalPlane>, List<HorizontalPlane>) Room()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            return (vertical, horizontal);
        }

        /// <summary>Coût du plus gros plan seul : une mise à jour peut le dépasser d'autant.</summary>
        static long LargestPlane(List<VerticalPlane> vertical, List<HorizontalPlane> horizontal)
        {
            var voxelizer = new PlaneVoxelizer();
            var points = new List<Vector3>();
            long largest = 0;
            foreach (VerticalPlane wall in vertical)
            {
                voxelizer.ResetVisited();
                voxelizer.AddWall(wall, Camera, points);
                largest = Math.Max(largest, voxelizer.Visited);
            }

            foreach (HorizontalPlane top in horizontal)
            {
                voxelizer.ResetVisited();
                voxelizer.AddColumn(top, 0f, Camera, points);
                largest = Math.Max(largest, voxelizer.Visited);
            }

            return largest;
        }

        static HashSet<(int, int, int)> Full(OccupancySnapshot snapshot)
        {
            var voxels = new HashSet<(int, int, int)>();
            var found = new List<VoxelIndex>();
            snapshot.CopyFullVoxels(-1f, 3f, found);
            foreach (VoxelIndex v in found)
            {
                voxels.Add((v.X, v.Y, v.Z));
            }

            return voxels;
        }

        [Test]
        public void ABudgetSpreadsTheFullComputationOverSeveralUpdatesAndEndsWithTheSameGrid()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            long budget = 12_000;
            long slack = LargestPlane(vertical, horizontal);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = budget };
            int updates = 0;
            do
            {
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                grid.Publish();
                updates++;
                Assert.LessOrEqual(volumes.Visited, budget + slack, "une mise à jour s'arrête au premier plan qui dépasse le budget");
                Assert.Greater(volumes.Recomputed, 0, "chaque mise à jour avance d'un plan au moins");
            }
            while (!volumes.Complete && updates < 50);

            Assert.IsTrue(volumes.Complete);
            Assert.Less(updates, PlaneVolumes.MaxIncompleteUpdates, "terminé par le budget, pas par le plafond");
            Assert.Greater(updates, 3, "75 000 opérations en tranches de 12 000 : plusieurs images");
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);

            volumes.Update(vertical, horizontal, Camera, grid, out _);
            Assert.IsTrue(volumes.Complete);
            Assert.AreEqual(0L, volumes.Visited, "plus rien à calculer");
        }

        [Test]
        public void NoVolumeLeavesTheGridWhileAnUpdateIsIncomplete()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = 8_000 };
            while (!volumes.Complete || volumes.PlaneCount == 0)
            {
                volumes.Update(vertical, horizontal, Camera, grid, out _);
            }

            grid.Publish();
            HashSet<(int, int, int)> before = Full(grid.Snapshot);

            // Tous les plans changent de contour (nouveaux tableaux, comme PlaneSource) et les
            // cloisons glissent de 30 cm : leurs anciens volumes ne sont plus dans la liste.
            for (int n = 0; n < vertical.Count; n++)
            {
                var boundary = (Vector3[])vertical[n].Boundary.Clone();
                for (int i = 0; n >= 4 && i < boundary.Length; i++)
                {
                    boundary[i].X += 0.3f;
                }

                vertical[n] = VerticalPlane.FromBoundary(vertical[n].Normal, boundary);
            }

            for (int n = 0; n < horizontal.Count; n++)
            {
                horizontal[n] = HorizontalPlane.FromBoundary(horizontal[n].Height, (Vector2[])horizontal[n].Boundary.Clone());
            }

            int incomplete = 0;
            do
            {
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                grid.Publish();
                if (!volumes.Complete)
                {
                    incomplete++;
                    Assert.IsTrue(before.IsSubsetOf(Full(grid.Snapshot)), "un mur remplacé reste plein tant que tous les plans n'ont pas leur volume");
                }
            }
            while (!volumes.Complete);

            Assert.Greater(incomplete, 0);
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void APlaneIsNotStarvedByPlanesThatChangeAtEveryUpdate()
        {
            // Un grand mur qui change à chaque mise à jour, devant une table nouvelle ; le budget
            // ne laisse passer qu'un plan par mise à jour.
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = 1 };
            HorizontalPlane floor = PlaneVolumesTests.Quad(0f, -5f, -5f, 5f, 5f);
            HorizontalPlane table = PlaneVolumesTests.Quad(0.75f, 1f, 1f, 2f, 2f);
            for (int update = 0; update < 2; update++)
            {
                VerticalPlane wall = VerticalPlane.Rectangle(new Vector3(-4f, 0f, 3f), new Vector3(4f, 0f, 3f), 0f, 2.5f + (0.01f * update), -Vector3.UnitZ);
                volumes.Update(new[] { wall }, new[] { floor, table }, Camera, grid, out _);
                Assert.AreEqual(1, volumes.Recomputed, "un plan par mise à jour");
            }

            grid.Publish();
            Assert.IsTrue(grid.Snapshot.IsOccupied(new Vector3(1.5f, 0.5f, 1.5f)), "la table passe à la deuxième mise à jour, avant le mur qui a encore changé");
        }

        [Test]
        public void AfterTooManyIncompleteUpdatesTheNextOneGoesToTheEnd()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = 1 };
            int updates = 0;
            while (!volumes.Complete || updates == 0)
            {
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                updates++;
            }

            Assert.AreEqual(PlaneVolumes.MaxIncompleteUpdates + 1, updates);
            grid.Publish();
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void TheOwnersTableIsSearchedOncePerBlockRunNotOncePerVoxel()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            volumes.Update(vertical, horizontal, Camera, new OccupancyGrid(), out _);
            Assert.Greater(volumes.VoxelCount, 35_000);
            Assert.LessOrEqual(volumes.BlockLookups, volumes.VoxelCount / 8, "les voxels d'un plan se suivent : leur bloc reste en cache");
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
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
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

            Assert.AreEqual(0L, allocated, "blocs, propriétaires et listes de points réutilisés");
        }
    }
}
