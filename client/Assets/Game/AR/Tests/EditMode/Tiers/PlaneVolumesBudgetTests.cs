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
    /// côté. Les garde-fous portent sur des nombres d'opérations, pas sur le temps.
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

        /// <summary>Tous les plans de la pièce remplacés par de nouveaux tableaux (cloisons
        /// décalées de 30 cm) : leurs anciens volumes sont à retirer.</summary>
        static void ReplaceAll(List<VerticalPlane> vertical, List<HorizontalPlane> horizontal, float shift)
        {
            for (int n = 0; n < vertical.Count; n++)
            {
                var boundary = (Vector3[])vertical[n].Boundary.Clone();
                for (int i = 0; n >= 4 && i < boundary.Length; i++)
                {
                    boundary[i].X += shift;
                }

                vertical[n] = VerticalPlane.FromBoundary(vertical[n].Normal, boundary);
            }

            for (int n = 0; n < horizontal.Count; n++)
            {
                horizontal[n] = HorizontalPlane.FromBoundary(horizontal[n].Height, (Vector2[])horizontal[n].Boundary.Clone());
            }
        }

        [Test]
        public void TheIncompleteCountRestartsAfterACompleteUpdate()
        {
            // Deux suites incomplètes séparées par une mise à jour complète : chacune est plus
            // courte que MaxIncompleteUpdates, leur somme non. La seconde respecte encore le budget.
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            long budget = 8_000;
            long slack = LargestPlane(vertical, horizontal);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = budget };
            int total = 0;
            for (int run = 0; run < 2; run++)
            {
                int updates = 0;
                do
                {
                    volumes.Update(vertical, horizontal, Camera, grid, out _);
                    updates++;
                    if (volumes.Recomputed > 0)
                    {
                        // Sinon, retrait seul des anciens volumes : une unité, jamais coupée.
                        Assert.LessOrEqual(volumes.Visited, budget + slack, $"suite {run}, mise à jour {updates} : dans le budget");
                    }
                }
                while (!volumes.Complete);

                Assert.Greater(updates, 3, $"suite {run} étalée");
                Assert.LessOrEqual(updates, PlaneVolumes.MaxIncompleteUpdates, $"suite {run} terminée par le budget");
                total += updates - 1;
                ReplaceAll(vertical, horizontal, 0.3f);
            }

            Assert.Greater(total, PlaneVolumes.MaxIncompleteUpdates, "sans remise à zéro, la seconde suite aurait été forcée");
        }

        [Test]
        public void RemovingOldVolumesCountsInTheBudget()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            long budget = 12_000;
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            var voxelizer = new PlaneVoxelizer();
            var points = new List<Vector3>();
            voxelizer.Voxelize(vertical, horizontal, Camera, points, out _);
            long released = points.Count; // voxels des anciens volumes, un voxel partagé une fois par plan
            ReplaceAll(vertical, horizontal, 0.3f);
            voxelizer.Voxelize(vertical, horizontal, Camera, points, out _);
            long computed = voxelizer.Visited;
            volumes.OperationBudget = budget;
            bool removedAlone = false;
            int updates = 0;
            long total = 0;
            do
            {
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                updates++;
                total += volumes.Visited;
                if (volumes.Complete && volumes.Recomputed > 0)
                {
                    Assert.LessOrEqual(volumes.Visited, budget, "plans et retrait d'une même mise à jour tiennent dans le budget");
                }

                if (volumes.Complete && volumes.Recomputed == 0)
                {
                    removedAlone = true;
                    Assert.Less(volumes.Visited, released, "retrait découpé (#531) : des anciens volumes sont rendus dans ce qui reste du budget du dernier plan");
                }
            }
            while (!volumes.Complete && updates < 20);

            Assert.IsTrue(volumes.Complete);
            Assert.IsTrue(removedAlone, "75 000 voxels à retirer ne tiennent pas avec le dernier plan : le reste du retrait ouvre la mise à jour suivante");
            Assert.AreEqual(computed + released, total, "le retrait compte un par voxel de chaque ancien volume, une seule fois");
            grid.Publish();
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void VoxelsLeftWithoutPlaneAreEmptiedOnlyWhenTheyFitInTheBudget()
        {
            // Une table changée (calcul, puis rendu de l'ancienne) et un mur retiré (rendu) tiennent
            // juste dans le budget ; le vidage des voxels du mur, non : il attend la suivante.
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            grid.Publish();
            HashSet<(int, int, int)> before = Full(grid.Snapshot);
            var voxelizer = new PlaneVoxelizer();
            var points = new List<Vector3>();
            voxelizer.AddColumn(horizontal[1], 0f, Camera, points);
            long table = voxelizer.Visited + points.Count;
            points.Clear();
            voxelizer.ResetVisited();
            VerticalPlane wall = vertical[3];
            voxelizer.AddWall(wall, Camera, points);
            volumes.OperationBudget = table + points.Count;
            Assert.Greater(voxelizer.Visited + points.Count, volumes.OperationBudget, "au retour du mur, son calcul et ses voxels rendus ne tiendraient pas ensemble");
            horizontal[1] = HorizontalPlane.FromBoundary(horizontal[1].Height, (Vector2[])horizontal[1].Boundary.Clone());
            vertical.RemoveAt(3);
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            grid.Publish();
            Assert.AreEqual((false, 1, volumes.OperationBudget), (volumes.Complete, volumes.Recomputed, volumes.Visited), "table calculée et mur rendu, vidage remis");
            Assert.IsTrue(before.IsSubsetOf(Full(grid.Snapshot)), "rien de retiré");

            // Le même mur revient (nouveau tableau) : ses voxels retrouvent un plan, il ne
            // reste presque rien à vider, et la mise à jour est complète.
            vertical.Add(VerticalPlane.FromBoundary(wall.Normal, (Vector3[])wall.Boundary.Clone()));
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            grid.Publish();
            Assert.AreEqual((true, 1), (volumes.Complete, volumes.Recomputed));
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void TheBudgetStopsAtTheFirstPlaneThatReachesIt()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            var voxelizer = new PlaneVoxelizer();
            voxelizer.AddWall(vertical[0], Camera, new List<Vector3>());
            var volumes = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = voxelizer.Visited };
            volumes.Update(vertical, horizontal, Camera, new OccupancyGrid(), out _);
            Assert.AreEqual((1, voxelizer.Visited), (volumes.Recomputed, volumes.Visited), "budget atteint exactement : le plan suivant attend");
        }

        [Test]
        public void AGridRebuiltFromScratchIsOnlyPublishedOnceComplete()
        {
            // Ce que fait OccupancyGridRunner après une tâche en échec : la grille de travail
            // repart de l'instantané, puis de zéro ; l'instantané ne perd aucun volume en route.
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = Room();
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            Assert.IsTrue(volumes.ReadyToPublish);
            grid.Publish();
            HashSet<(int, int, int)> published = Full(grid.Snapshot);

            grid.ResetToSnapshot();
            grid.ReplaceAll(null);
            volumes.Clear();
            volumes.OperationBudget = 12_000;
            int updates = 0;
            do
            {
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                updates++;
                if (volumes.ReadyToPublish)
                {
                    grid.Publish();
                }

                Assert.IsTrue(published.IsSubsetOf(Full(grid.Snapshot)), $"mise à jour {updates} : aucun volume perdu par l'instantané");
            }
            while (!volumes.Complete);

            Assert.Greater(updates, 1);
            PlaneVolumesTests.AssertSameAsFullRecompute(grid.Snapshot, vertical, horizontal);

            // Une mise à jour étalée ordinaire, elle, se publie à chaque image : elle ne retire rien.
            ReplaceAll(vertical, horizontal, 0.3f);
            volumes.Update(vertical, horizontal, Camera, grid, out _);
            Assert.IsFalse(volumes.Complete);
            Assert.IsTrue(volumes.ReadyToPublish);
        }
    }
}
