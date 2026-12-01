using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Instantané de lecture : seuil de plein, publication, tranche de hauteur.</summary>
    public sealed class OccupancySnapshotTests
    {
        static readonly Vector3 Here = new Vector3(0.25f, 1.25f, 0.35f);

        [Test]
        public void VoxelIsFullFromThreeMeasures()
        {
            var grid = new OccupancyGrid();
            for (int image = 1; image <= 4; image++)
            {
                grid.MarkHit(Here);
                grid.Commit(Vector3.Zero);
                grid.Publish();
                Assert.AreEqual(image >= 3, grid.Snapshot.IsOccupied(Here), "image " + image);
            }

            Assert.IsTrue(grid.Snapshot.IsVoxelFull(2, 12, 3));

            // Trois mesures d'une même image suffisent aussi ; deux, non.
            Vector3 other = Here + new Vector3(1f, 0f, 0f);
            grid.MarkHit(other);
            grid.MarkHit(other);
            grid.MarkHit(Here + new Vector3(2f, 0f, 0f));
            grid.MarkHit(Here + new Vector3(2f, 0f, 0f));
            grid.MarkHit(Here + new Vector3(2f, 0f, 0f));
            grid.Commit(Vector3.Zero);
            grid.Publish();
            Assert.IsFalse(grid.Snapshot.IsOccupied(other));
            Assert.IsTrue(grid.Snapshot.IsOccupied(Here + new Vector3(2f, 0f, 0f)));
            Assert.IsFalse(grid.Snapshot.IsOccupied(Here + new Vector3(0.1f, 0f, 0f)));
            Assert.IsFalse(grid.Snapshot.IsOccupied(new Vector3(float.NaN, 0f, 0f)));
        }

        [Test]
        public void SnapshotOnlyChangesWhenPublished()
        {
            var grid = new OccupancyGrid();
            OccupancySnapshot snapshot = grid.Snapshot;
            Fill(grid, Here);
            Assert.IsFalse(snapshot.IsOccupied(Here), "rien n'est visible avant Publish");
            Assert.AreEqual(0, snapshot.BlockCount);

            Assert.IsTrue(grid.Publish());
            Assert.AreSame(snapshot, grid.Snapshot);
            Assert.IsTrue(snapshot.IsOccupied(Here));
            int version = snapshot.Version;
            Assert.IsFalse(grid.Publish(), "rien n'a changé depuis");
            Assert.AreEqual(version, snapshot.Version);

            // La grille d'écriture se vide ; l'instantané garde l'ancien état jusqu'à Publish.
            for (int image = 0; image < 3; image++)
            {
                grid.MarkFree(Here);
                grid.Commit(Vector3.Zero);
            }

            Assert.AreEqual(0, grid.BlockCount);
            Assert.IsTrue(snapshot.IsOccupied(Here));
            Assert.IsTrue(grid.Publish());
            Assert.IsFalse(snapshot.IsOccupied(Here));
            Assert.AreEqual(0, snapshot.BlockCount);
            Assert.AreEqual(version + 1, snapshot.Version);
        }

        [Test]
        public void BlocksRemovedByDistanceLeaveTheSnapshot()
        {
            var grid = new OccupancyGrid();
            Fill(grid, Here);
            grid.Publish();
            grid.Commit(new Vector3(40f, 0f, 0f));
            grid.Publish();
            Assert.IsFalse(grid.Snapshot.IsOccupied(Here));
            Assert.AreEqual(0, grid.Snapshot.BlockCount);
        }

        [Test]
        public void NegativeCoordinatesRoundDown()
        {
            var grid = new OccupancyGrid();
            Fill(grid, new Vector3(-0.05f, -0.05f, -3.25f));
            grid.Publish();
            Assert.IsTrue(grid.Snapshot.IsOccupied(new Vector3(-0.09f, -0.01f, -3.21f)));
            Assert.IsTrue(grid.Snapshot.IsVoxelFull(-1, -1, -33));
            Assert.IsFalse(grid.Snapshot.IsOccupied(new Vector3(0.01f, -0.05f, -3.25f)));
            Assert.IsFalse(grid.Snapshot.IsOccupied(new Vector3(-0.05f, -0.05f, -3.15f)));
        }

        [Test]
        public void CopyFullVoxelsReturnsTheHeightSlice()
        {
            var grid = new OccupancyGrid();
            Fill(
                grid,
                new Vector3(0.05f, 0.15f, 0.05f),
                new Vector3(0.05f, 0.25f, 0.05f),
                new Vector3(-2.05f, 1.75f, 3.05f),
                new Vector3(0.05f, 1.85f, 0.05f),
                new Vector3(0.05f, -0.05f, 0.05f));
            grid.MarkHit(new Vector3(0.55f, 1f, 0.55f));
            grid.Commit(Vector3.Zero);
            grid.Publish();

            // Tranche de navigation de l'annexe E : entre 0,2 m et 1,8 m. Le voxel compté une
            // seule fois n'est pas plein, ceux en y = 1 (0,1 à 0,2 m), 18 et -1 sont hors tranche.
            var voxels = new List<VoxelIndex>();
            Assert.AreEqual(2, grid.Snapshot.CopyFullVoxels(0.2f, 1.8f, voxels));
            voxels.Sort((a, b) => a.Y.CompareTo(b.Y));
            Assert.AreEqual(2, voxels.Count);
            Assert.AreEqual(0, voxels[0].X);
            Assert.AreEqual(2, voxels[0].Y);
            Assert.AreEqual(0, voxels[0].Z);
            Assert.AreEqual(-21, voxels[1].X);
            Assert.AreEqual(17, voxels[1].Y);
            Assert.AreEqual(30, voxels[1].Z);

            Assert.AreEqual(5, grid.Snapshot.CopyFullVoxels(float.NegativeInfinity, float.PositiveInfinity, voxels));
            Assert.AreEqual(7, voxels.Count, "les résultats s'ajoutent à la liste");
        }

        static void Fill(OccupancyGrid grid, params Vector3[] positions)
        {
            for (int image = 0; image < 3; image++)
            {
                foreach (Vector3 position in positions)
                {
                    grid.MarkHit(position);
                }

                grid.Commit(Vector3.Zero);
            }
        }
    }
}
