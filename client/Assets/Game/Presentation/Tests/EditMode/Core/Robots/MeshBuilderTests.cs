using System;
using System.Numerics;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class MeshBuilderTests
    {
        private const float Tolerance = 1e-4f;

        /// <summary>Chaque triangle : indices valides, normale unitaire égale à (b − a) × (c − a)
        /// normalisé (faces avant de Unity), tournée à l'opposé de <paramref name="inside"/>.</summary>
        internal static void AssertOutwardFaces(MeshBuilder mesh, Vector3 inside)
        {
            Assert.AreEqual(mesh.VertexCount, mesh.Normals.Count);
            for (int s = 0; s < MeshBuilder.SurfaceCount; s++)
            {
                var triangles = mesh.Triangles((Surface)s);
                Assert.AreEqual(0, triangles.Count % 3);
                for (int t = 0; t < triangles.Count; t += 3)
                {
                    Vector3 a = mesh.Positions[triangles[t]];
                    Vector3 b = mesh.Positions[triangles[t + 1]];
                    Vector3 c = mesh.Positions[triangles[t + 2]];
                    Vector3 winding = Vector3.Cross(b - a, c - a);
                    Assert.Greater(winding.Length(), 0f, "triangle dégénéré");
                    Vector3 normal = mesh.Normals[triangles[t]];
                    Assert.AreEqual(1f, normal.Length(), Tolerance);
                    Assert.AreEqual(1f, Vector3.Dot(Vector3.Normalize(winding), normal), Tolerance, "normale et ordre des sommets");
                    Assert.Greater(Vector3.Dot(normal, ((a + b + c) / 3f) - inside), 0f, "face tournée vers l'intérieur");
                }
            }
        }

        private static void AssertVector(Vector3 expected, Vector3 actual)
        {
            Assert.AreEqual(expected.X, actual.X, Tolerance, "x");
            Assert.AreEqual(expected.Y, actual.Y, Tolerance, "y");
            Assert.AreEqual(expected.Z, actual.Z, Tolerance, "z");
        }

        [Test]
        public void A_box_has_twelve_outward_triangles_and_its_size()
        {
            var mesh = new MeshBuilder();
            var center = new Vector3(1f, 2f, 3f);
            mesh.AddBox(center, new Vector3(0.2f, 0.4f, 0.6f), Quaternion.Identity, Surface.Plate);
            Assert.AreEqual(12, mesh.TriangleCount);
            Assert.AreEqual(36, mesh.Triangles(Surface.Plate).Count);
            Assert.AreEqual(0, mesh.Triangles(Surface.Metal).Count);
            AssertOutwardFaces(mesh, center);
            var (min, max) = mesh.Bounds();
            AssertVector(center - new Vector3(0.1f, 0.2f, 0.3f), min);
            AssertVector(center + new Vector3(0.1f, 0.2f, 0.3f), max);
        }

        [Test]
        public void A_rotated_box_keeps_outward_faces()
        {
            var mesh = new MeshBuilder();
            mesh.AddBox(Vector3.Zero, new Vector3(1f, 2f, 3f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f), Surface.Metal);
            AssertOutwardFaces(mesh, Vector3.Zero);
            var (min, max) = mesh.Bounds();
            AssertVector(new Vector3(-1f, -0.5f, -1.5f), min);
            AssertVector(new Vector3(1f, 0.5f, 1.5f), max);
        }

        [TestCase(3)]
        [TestCase(6)]
        [TestCase(8)]
        public void A_prism_has_four_triangles_per_side_minus_four(int sides)
        {
            var mesh = new MeshBuilder();
            mesh.AddPrism(Vector3.UnitY, 0.5f, 0.25f, 2f, sides, Quaternion.Identity, Surface.Metal);
            Assert.AreEqual((4 * sides) - 4, mesh.TriangleCount);
            AssertOutwardFaces(mesh, Vector3.UnitY);
            var (min, max) = mesh.Bounds();
            Assert.AreEqual(0f, min.Y, Tolerance);
            Assert.AreEqual(2f, max.Y, Tolerance);
            Assert.LessOrEqual(max.X, 0.5f + Tolerance);
        }

        [Test]
        public void A_prism_turned_flat_lies_along_its_new_axis()
        {
            var mesh = new MeshBuilder();
            mesh.AddPrism(Vector3.Zero, 0.1f, 0.1f, 1f, 8, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f), Surface.Metal);
            AssertOutwardFaces(mesh, Vector3.Zero);
            var (min, max) = mesh.Bounds();
            Assert.AreEqual(1f, max.Z - min.Z, Tolerance);
            Assert.LessOrEqual(max.Y - min.Y, 0.2f + Tolerance);
        }

        [Test]
        public void A_gem_is_an_octahedron_of_its_radius()
        {
            var mesh = new MeshBuilder();
            mesh.AddGem(Vector3.UnitX, 0.1f, Surface.Glow);
            Assert.AreEqual(8, mesh.TriangleCount);
            Assert.AreEqual(24, mesh.Triangles(Surface.Glow).Count);
            AssertOutwardFaces(mesh, Vector3.UnitX);
            var (min, max) = mesh.Bounds();
            AssertVector(new Vector3(0.9f, -0.1f, -0.1f), min);
            AssertVector(new Vector3(1.1f, 0.1f, 0.1f), max);
        }

        [Test]
        public void Bounds_can_start_at_a_later_vertex()
        {
            var mesh = new MeshBuilder();
            mesh.AddGem(Vector3.Zero, 1f, Surface.Glow);
            int first = mesh.VertexCount;
            mesh.AddGem(new Vector3(5f, 0f, 0f), 1f, Surface.Glow);
            Assert.AreEqual(4f, mesh.Bounds(first).Min.X, Tolerance);
            Assert.AreEqual(-1f, mesh.Bounds().Min.X, Tolerance);
        }

        [Test]
        public void Invalid_volumes_are_refused()
        {
            var mesh = new MeshBuilder();
            Assert.Throws<ArgumentOutOfRangeException>(() => mesh.AddBox(Vector3.Zero, new Vector3(1f, 0f, 1f), Quaternion.Identity, Surface.Metal));
            Assert.Throws<ArgumentOutOfRangeException>(() => mesh.AddPrism(Vector3.Zero, 1f, 1f, 1f, 2, Quaternion.Identity, Surface.Metal));
            Assert.Throws<ArgumentOutOfRangeException>(() => mesh.AddPrism(Vector3.Zero, 1f, 1f, 1f, MeshBuilder.MaxSides + 1, Quaternion.Identity, Surface.Metal));
            Assert.Throws<ArgumentOutOfRangeException>(() => mesh.AddPrism(Vector3.Zero, 1f, float.NaN, 1f, 6, Quaternion.Identity, Surface.Metal));
            Assert.Throws<ArgumentOutOfRangeException>(() => mesh.AddGem(Vector3.Zero, 0f, Surface.Glow));
            Assert.AreEqual(0, mesh.VertexCount);
        }
    }
}
