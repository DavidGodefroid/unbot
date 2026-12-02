using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Plans vers voxels du niveau C (annexe E, « Niveau C, sans profondeur »). Sans Unity.</summary>
    public sealed class PlaneVoxelizerTests
    {
        const float Floor = -1.3f;
        static readonly Vector3 Camera = new Vector3(0f, 0f, 0f);
        static readonly HorizontalPlane FloorPlane = HorizontalPlane.FromBounds(Floor, -3f, -3f, 3f, 3f);

        static OccupancySnapshot Grid(IReadOnlyList<VerticalPlane> vertical, IReadOnlyList<HorizontalPlane> horizontal, OccupancyGrid grid = null)
        {
            grid ??= new OccupancyGrid();
            var points = new List<Vector3>();
            new PlaneVoxelizer().Voxelize(vertical, horizontal, Camera, points, out _);
            grid.ReplaceAll(points);
            grid.Publish();
            return grid.Snapshot;
        }

        [TestCase(2f, 1)]
        [TestCase(2.03f, 2)]
        [TestCase(2.07f, 2)]
        public void AVerticalPlaneIsFullOverItsSurfaceTenCentimetresBehindItsFace(float face, int maxLayers)
        {
            // Mur vu depuis la caméra (z < face) : sa normale regarde vers -Z.
            VerticalPlane wall = VerticalPlane.Rectangle(new Vector3(-1f, 0f, face), new Vector3(1f, 0f, face), Floor, Floor + 2f, -Vector3.UnitZ);
            OccupancySnapshot snapshot = Grid(new[] { wall }, null);
            for (float x = -0.95f; x < 1f; x += 0.1f)
            {
                for (float y = Floor + 0.05f; y < Floor + 2f; y += 0.1f)
                {
                    Assert.IsTrue(snapshot.IsOccupied(new Vector3(x, y, face + 0.05f)), $"derrière la face ({x}, {y})");
                    Assert.IsFalse(snapshot.IsOccupied(new Vector3(x, y, face - 0.11f)), "devant la face, au voxel près");
                    Assert.IsFalse(snapshot.IsOccupied(new Vector3(x, y, face + 0.21f)), "au-delà de l'épaisseur");
                }
            }

            int layers = 0;
            for (int k = -1; k < 4; k++)
            {
                layers += snapshot.IsOccupied(new Vector3(0.05f, 0f, (MathF.Floor(face * 10f) + k + 0.5f) / 10f)) ? 1 : 0;
            }

            Assert.That(layers, Is.InRange(1, maxLayers), "épaisseur en voxels");
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(1.15f, 0f, face + 0.05f)), "rien au-delà du contour");
            Assert.IsFalse(snapshot.IsLineClear(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 4f)), "le mur coupe la ligne");
        }

        [Test]
        public void AnObliqueWallIsFilledAlongItsWholeLength()
        {
            var normal = Vector3.Normalize(new Vector3(-1f, 0f, -1f));
            VerticalPlane wall = VerticalPlane.Rectangle(new Vector3(0f, 0f, 2f), new Vector3(2f, 0f, 0f), Floor, Floor + 2f, normal);
            OccupancySnapshot snapshot = Grid(new[] { wall }, null);
            for (float t = 0.05f; t < 1f; t += 0.05f)
            {
                Vector3 along = new Vector3(2f * t, 0f, 2f * (1f - t)) - (normal * 0.05f);
                Assert.IsTrue(snapshot.IsOccupied(along), "à " + t);
                Assert.IsFalse(snapshot.IsOccupied(along + (normal * 0.25f)), "devant, à " + t);
            }
        }

        [Test]
        public void AHighHorizontalPlaneBecomesAVolumeDownToTheFloorAndALowOneDoesNot()
        {
            HorizontalPlane table = HorizontalPlane.FromBounds(Floor + 0.75f, 1f, 1f, 1.6f, 1.4f);
            HorizontalPlane step = HorizontalPlane.FromBounds(Floor + 0.25f, -2f, -2f, -1f, -1f);
            OccupancySnapshot snapshot = Grid(null, new[] { FloorPlane, table, step });
            for (float y = Floor + 0.05f; y < Floor + 0.75f; y += 0.1f)
            {
                Assert.IsTrue(snapshot.IsOccupied(new Vector3(1.3f, y, 1.2f)), "sous la table à " + y);
                Assert.IsFalse(snapshot.IsOccupied(new Vector3(-1.5f, y, -1.5f)), "marche de 25 cm : rien");
            }

            Assert.IsFalse(snapshot.IsOccupied(new Vector3(1.3f, Floor + 0.85f, 1.2f)), "rien au-dessus de la table");
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(1.3f, Floor - 0.05f, 1.2f)), "rien sous le sol");
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(0f, Floor + 0.05f, 0f)), "le sol lui-même n'est pas extrudé");
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(1.75f, Floor + 0.35f, 1.2f)), "rien hors de l'emprise");
        }

        [Test]
        public void WithoutAKnownFloorOnlyVerticalPlanesCount()
        {
            // Seul plan horizontal : au-dessus de la caméra, donc pas un sol.
            HorizontalPlane shelf = HorizontalPlane.FromBounds(0.5f, 1f, 1f, 1.6f, 1.4f);
            VerticalPlane wall = VerticalPlane.Rectangle(new Vector3(-1f, 0f, 2f), new Vector3(1f, 0f, 2f), Floor, Floor + 2f, -Vector3.UnitZ);
            var points = new List<Vector3>();
            Assert.IsFalse(new PlaneVoxelizer().Voxelize(null, new[] { shelf }, Camera, points, out _));
            Assert.IsEmpty(points);
            Assert.IsFalse(new PlaneVoxelizer().Voxelize(new[] { wall }, new[] { shelf }, Camera, points, out _));
            Assert.IsNotEmpty(points);
            foreach (Vector3 point in points)
            {
                Assert.Greater(point.Z, 2f, "seul le mur compte");
            }
        }

        [Test]
        public void NothingIsKeptBeyondTheGridRadius()
        {
            VerticalPlane far = VerticalPlane.Rectangle(new Vector3(-1f, 0f, 16f), new Vector3(1f, 0f, 16f), Floor, Floor + 2f, -Vector3.UnitZ);
            var points = new List<Vector3>();
            new PlaneVoxelizer().Voxelize(new[] { far }, null, Camera, points, out _);
            Assert.IsEmpty(points, "annexe E, étape 8 : 15 m");
            new PlaneVoxelizer(new OccupancySettings { KeepRadius = 20f }).Voxelize(new[] { far }, null, Camera, points, out _);
            Assert.IsNotEmpty(points);
        }

        [Test]
        public void ArgumentsAreValidated()
        {
            Assert.Throws<ArgumentNullException>(() => new PlaneVoxelizer().Voxelize(null, null, Camera, null, out _));
            Assert.Throws<InvalidOperationException>(() => new PlaneVoxelizer { Thickness = 0.01f }.Voxelize(null, null, Camera, new List<Vector3>(), out _));
        }
    }
}
