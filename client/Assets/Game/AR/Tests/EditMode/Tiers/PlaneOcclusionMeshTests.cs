using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Maillage d'occlusion du niveau C (annexe E : « le rendu masque les robots derrière
    /// ces volumes »), fait des mêmes volumes que la grille. Sans Unity.</summary>
    public sealed class PlaneOcclusionMeshTests
    {
        static readonly Vector3 Camera = new Vector3(0f, 1.6f, 0f);

        /// <summary>Vrai si le point est dans le maillage fermé : nombre impair de triangles
        /// coupés par une demi-droite (Möller-Trumbore).</summary>
        static bool Inside(PlaneOcclusionMesh mesh, Vector3 point)
        {
            Vector3 dir = Vector3.Normalize(new Vector3(0.123f, 0.456f, 0.789f));
            int crossings = 0;
            List<Vector3> v = mesh.Vertices;
            List<int> t = mesh.Triangles;
            for (int n = 0; n < t.Count; n += 3)
            {
                Vector3 a = v[t[n]], e1 = v[t[n + 1]] - a, e2 = v[t[n + 2]] - a;
                Vector3 p = Vector3.Cross(dir, e2);
                float det = Vector3.Dot(e1, p);
                if (MathF.Abs(det) < 1e-9f)
                {
                    continue;
                }

                Vector3 s = point - a;
                float u = Vector3.Dot(s, p) / det;
                Vector3 q = Vector3.Cross(s, e1);
                float w = Vector3.Dot(dir, q) / det;
                if (u >= 0f && w >= 0f && u + w <= 1f && Vector3.Dot(e2, q) / det > 0f)
                {
                    crossings++;
                }
            }

            return crossings % 2 == 1;
        }

        static (PlaneOcclusionMesh Mesh, OccupancySnapshot Grid, List<VerticalPlane> Vertical, List<HorizontalPlane> Horizontal) Room()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            var mesh = new PlaneOcclusionMesh(new PlaneVoxelizer());
            Assert.IsTrue(mesh.Build(vertical, horizontal, Camera));
            var grid = new OccupancyGrid();
            new PlaneVolumes(new PlaneVoxelizer()).Update(vertical, horizontal, Camera, grid, out _);
            grid.Publish();
            return (mesh, grid.Snapshot, vertical, horizontal);
        }

        [Test]
        public void EachWallIsAPrismOfItsOutlineTenCentimetresDeepBehindItsFace()
        {
            VerticalPlane wall = VerticalPlane.Rectangle(new Vector3(-1f, 0f, 2f), new Vector3(1f, 0f, 2f), 0f, 2f, -Vector3.UnitZ);
            var mesh = new PlaneOcclusionMesh(new PlaneVoxelizer());
            Assert.IsFalse(mesh.Build(new[] { wall }, null, Camera), "sans sol : murs seulement");
            Assert.AreEqual(8, mesh.Vertices.Count);
            Assert.AreEqual(3 * (2 + 2 + 8), mesh.Triangles.Count, "deux bouts de deux triangles, quatre côtés de deux");
            foreach (Vector3 v in mesh.Vertices)
            {
                Assert.That(v.Z, Is.EqualTo(2f).Within(1e-5f).Or.EqualTo(2.1f).Within(1e-5f));
            }

            Assert.IsTrue(Inside(mesh, new Vector3(0.3f, 1f, 2.05f)));
            Assert.IsFalse(Inside(mesh, new Vector3(0.3f, 1f, 1.95f)), "devant la face");
            Assert.IsFalse(Inside(mesh, new Vector3(0.3f, 1f, 2.15f)), "au-delà de l'épaisseur");
            Assert.IsFalse(Inside(mesh, new Vector3(1.05f, 1f, 2.05f)), "au-delà du contour");
        }

        [Test]
        public void TheMeshHoldsTheSameVolumesAsTheGrid()
        {
            var (mesh, grid, vertical, horizontal) = Room();
            foreach (VerticalPlane wall in vertical)
            {
                Vector3 a = wall.Boundary[0], c = wall.Boundary[2];
                Vector3 middle = ((a + c) * 0.5f) - (wall.Normal * 0.05f);
                Assert.IsTrue(Inside(mesh, middle), "cœur du mur " + middle);
                Assert.IsTrue(grid.IsOccupied(middle), "plein dans la grille " + middle);
                Vector3 before = middle + (wall.Normal * 0.2f);
                Assert.IsFalse(Inside(mesh, before), "devant le mur " + before);
                Assert.IsFalse(grid.IsOccupied(before));
            }

            foreach (HorizontalPlane plane in horizontal)
            {
                var middle = new Vector3((plane.MinX + plane.MaxX) * 0.5f, plane.Height * 0.5f, (plane.MinZ + plane.MaxZ) * 0.5f);
                bool volume = plane.Height > 0.3f;
                Assert.AreEqual(volume, Inside(mesh, middle), "sous le plan à " + plane.Height);
                if (volume)
                {
                    Assert.IsTrue(grid.IsOccupied(middle));
                    Assert.IsFalse(Inside(mesh, middle + new Vector3(0f, plane.Height, 0f)), "rien au-dessus");
                }
            }
        }

        [Test]
        public void TheMeshIsRebuiltOnlyWhenThePlanesChangeAndOnlyAtTierC()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            PlaneVolumesTests.Room(vertical, horizontal);
            var mesh = new PlaneOcclusionMesh(new PlaneVoxelizer());
            Assert.IsFalse(mesh.Update(false, 1, vertical, horizontal, Camera), "niveaux A et B : rien");
            Assert.IsFalse(mesh.Active);
            Assert.IsEmpty(mesh.Vertices);

            Assert.IsTrue(mesh.Update(true, 1, vertical, horizontal, Camera));
            Assert.IsTrue(mesh.Active);
            int count = mesh.Vertices.Count;
            Assert.Greater(count, 0);
            Assert.IsFalse(mesh.Update(true, 1, vertical, horizontal, Camera), "mêmes plans : pas de reconstruction");

            vertical.RemoveAt(0);
            Assert.IsTrue(mesh.Update(true, 2, vertical, horizontal, Camera), "les plans ont changé");
            Assert.AreEqual(count - 8, mesh.Vertices.Count);

            Assert.IsTrue(mesh.Update(false, 2, vertical, horizontal, Camera), "fin du niveau C");
            Assert.IsFalse(mesh.Active);
            Assert.IsEmpty(mesh.Vertices);
            Assert.IsTrue(mesh.Update(true, 2, vertical, horizontal, Camera), "retour au niveau C : reconstruit");
        }

        [Test]
        public void ARectangleWithoutOutlineIsExtrudedFromItsBounds()
        {
            var mesh = new PlaneOcclusionMesh(new PlaneVoxelizer());
            HorizontalPlane floor = HorizontalPlane.FromBounds(0f, -3f, -3f, 3f, 3f);
            HorizontalPlane table = HorizontalPlane.FromBounds(0.75f, 1f, 1f, 2f, 1.5f);
            Assert.IsTrue(mesh.Build(null, new[] { floor, table }, Camera));
            Assert.AreEqual(8, mesh.Vertices.Count, "le sol n'est pas extrudé");
            Assert.IsTrue(Inside(mesh, new Vector3(1.5f, 0.4f, 1.25f)));
            Assert.IsFalse(Inside(mesh, new Vector3(2.1f, 0.4f, 1.25f)));
            Assert.Throws<ArgumentNullException>(() => new PlaneOcclusionMesh(null));
        }
    }
}
