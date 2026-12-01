using System;
using System.Numerics;
using Game.AR.Occupancy;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Requêtes de l'instantané : Raycast (DDA) et IsLineClear.</summary>
    public sealed class OccupancyRaycastTests
    {
        const float Tolerance = 1e-4f;

        /// <summary>Plan plein d'un voxel d'épaisseur en z ∈ [2 ; 2,1[, de 4 m de côté.</summary>
        static OccupancySnapshot Wall()
        {
            var grid = new OccupancyGrid();
            for (int image = 0; image < 3; image++)
            {
                for (int x = -20; x < 20; x++)
                {
                    for (int y = -20; y < 20; y++)
                    {
                        grid.MarkHit(Center(x, y, 20));
                    }
                }

                grid.Commit(Vector3.Zero);
            }

            grid.Publish();
            return grid.Snapshot;
        }

        static OccupancySnapshot Voxels(params Vector3[] centers)
        {
            var grid = new OccupancyGrid();
            for (int image = 0; image < 3; image++)
            {
                foreach (Vector3 center in centers)
                {
                    grid.MarkHit(center);
                }

                grid.Commit(Vector3.Zero);
            }

            grid.Publish();
            return grid.Snapshot;
        }

        static Vector3 Center(int x, int y, int z)
        {
            return new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * 0.1f;
        }

        [Test]
        public void AxisParallelRayHitsTheFirstFullVoxel()
        {
            OccupancySnapshot wall = Wall();
            Assert.IsTrue(wall.Raycast(new Vector3(0.05f, 0.05f, 0.05f), Vector3.UnitZ, 10f, out GeometryHit hit));
            Assert.That(hit.Distance, Is.EqualTo(1.95f).Within(Tolerance));
            Assert.That(hit.Point.Z, Is.EqualTo(2f).Within(Tolerance));
            Assert.That(hit.Point.X, Is.EqualTo(0.05f).Within(Tolerance));

            // Depuis l'autre côté, vers -Z : entrée par la face z = 2,1.
            Assert.IsTrue(wall.Raycast(new Vector3(-0.35f, 0.05f, 3f), -Vector3.UnitZ, 10f, out hit));
            Assert.That(hit.Distance, Is.EqualTo(0.9f).Within(Tolerance));

            Assert.IsFalse(wall.Raycast(new Vector3(0.05f, 0.05f, 0.05f), Vector3.UnitX, 10f, out hit));
            Assert.IsFalse(wall.Raycast(new Vector3(0.05f, 0.05f, 0.05f), -Vector3.UnitZ, 10f, out hit));
            Assert.AreEqual(0f, hit.Distance);
        }

        [Test]
        public void MaxDistanceIsRespected()
        {
            OccupancySnapshot wall = Wall();
            Vector3 origin = new Vector3(0.05f, 0.05f, 0f);
            Assert.IsFalse(wall.Raycast(origin, Vector3.UnitZ, 1.99f, out _));
            Assert.IsTrue(wall.Raycast(origin, Vector3.UnitZ, 2.01f, out _));
            Assert.IsTrue(wall.Raycast(origin, Vector3.UnitZ, float.PositiveInfinity, out GeometryHit hit));
            Assert.That(hit.Distance, Is.EqualTo(2f).Within(Tolerance));
            Assert.IsFalse(wall.Raycast(origin, Vector3.UnitZ, 0f, out _));
        }

        [Test]
        public void OriginInsideAFullVoxelHitsAtDistanceZero()
        {
            OccupancySnapshot wall = Wall();
            Vector3 origin = new Vector3(0.05f, 0.05f, 2.05f);
            Assert.IsTrue(wall.Raycast(origin, Vector3.UnitX, 5f, out GeometryHit hit));
            Assert.AreEqual(0f, hit.Distance);
            Assert.AreEqual(origin, hit.Point);
            Assert.IsTrue(wall.Raycast(origin, Vector3.UnitZ, 0f, out _));
        }

        [Test]
        public void DirectionIsNormalised()
        {
            OccupancySnapshot wall = Wall();
            Assert.IsTrue(wall.Raycast(new Vector3(0.05f, 0.05f, 0f), new Vector3(0f, 0f, 25f), 3f, out GeometryHit hit));
            Assert.That(hit.Distance, Is.EqualTo(2f).Within(Tolerance));
        }

        [Test]
        public void DegenerateInputsHitNothingAndDoNotThrow()
        {
            OccupancySnapshot wall = Wall();
            Vector3 origin = new Vector3(0.05f, 0.05f, 0f);
            float nan = float.NaN;
            float inf = float.PositiveInfinity;
            Assert.IsFalse(wall.Raycast(origin, Vector3.Zero, 10f, out _));
            Assert.IsFalse(wall.Raycast(origin, new Vector3(nan, 0f, 1f), 10f, out _));
            Assert.IsFalse(wall.Raycast(origin, new Vector3(0f, 0f, inf), 10f, out _));
            Assert.IsFalse(wall.Raycast(new Vector3(nan, 0f, 0f), Vector3.UnitZ, 10f, out _));
            Assert.IsFalse(wall.Raycast(new Vector3(0f, -inf, 0f), Vector3.UnitZ, 10f, out _));
            Assert.IsFalse(wall.Raycast(origin, Vector3.UnitZ, nan, out _));
            Assert.IsFalse(wall.Raycast(origin, Vector3.UnitZ, -1f, out _));
            Assert.IsFalse(wall.Raycast(new Vector3(0f, 0f, 1e9f), -Vector3.UnitZ, 10f, out _));
            Assert.IsFalse(new OccupancyGrid().Snapshot.Raycast(origin, Vector3.UnitZ, inf, out _));
            Assert.IsFalse(wall.IsLineClear(origin, new Vector3(nan, 0f, 3f)));
            Assert.IsFalse(wall.IsLineClear(origin, new Vector3(0f, inf, 3f)));
        }

        [Test]
        public void DiagonalRaysNeverSkipAVoxel()
        {
            // Voxels pleins tirés au hasard ; chaque rayon est comparé à un échantillonnage fin
            // (2 mm) du même rayon. Le DDA ne doit jamais toucher plus loin que l'échantillonnage,
            // et ce qu'il touche doit être plein.
            var random = new Random(20261201);
            var centers = new Vector3[4000];
            for (int n = 0; n < centers.Length; n++)
            {
                centers[n] = Center(random.Next(-20, 20), random.Next(-20, 20), random.Next(-20, 20));
            }

            OccupancySnapshot snapshot = Voxels(centers);
            int hits = 0;
            for (int n = 0; n < 400; n++)
            {
                Vector3 origin = new Vector3(Next(random), Next(random), Next(random)) * 2.5f;
                Vector3 direction = Vector3.Normalize(new Vector3(Next(random), Next(random), Next(random)));
                float sampled = float.PositiveInfinity;
                for (float t = 0f; t <= 6f && float.IsPositiveInfinity(sampled); t += 0.002f)
                {
                    sampled = snapshot.IsOccupied(origin + (direction * t)) ? t : sampled;
                }

                bool hit = snapshot.Raycast(origin, direction, 6f, out GeometryHit found);
                if (!float.IsPositiveInfinity(sampled))
                {
                    Assert.IsTrue(hit, "rayon " + n + " : voxel sauté");
                    Assert.That(found.Distance, Is.LessThanOrEqualTo(sampled + Tolerance), "rayon " + n);
                }

                if (hit)
                {
                    hits++;
                    Assert.IsTrue(snapshot.IsOccupied(origin + (direction * (found.Distance + 2e-4f))), "rayon " + n);
                }
            }

            Assert.That(hits, Is.GreaterThan(100), "le tirage doit produire assez d'impacts pour être probant");
        }

        [Test]
        public void ExactDiagonalThroughVoxelCornersIsBlockedByAFullVoxel()
        {
            // Rayon le long de la diagonale x = y, qui passe par les coins des voxels.
            OccupancySnapshot snapshot = Voxels(Center(7, 7, 0));
            Vector3 direction = Vector3.Normalize(new Vector3(1f, 1f, 0f));
            Assert.IsTrue(snapshot.Raycast(new Vector3(0f, 0f, 0.05f), direction, 5f, out GeometryHit hit));
            Assert.That(hit.Distance, Is.EqualTo(0.7f * MathF.Sqrt(2f)).Within(Tolerance));
        }

        [Test]
        public void PointExactlyOnAVoxelFaceIsInTheSameVoxelForWritesAndQueries()
        {
            // 0,7f vaut un peu moins de 0,7 et 0,1f un peu plus de 0,1 : selon la formule, le
            // point tombe dans le voxel 6 ou 7. Écriture, IsOccupied et DDA doivent s'accorder.
            for (int k = -30; k <= 30; k++)
            {
                var onFace = new Vector3(k * 0.1f, 0.05f, 0.75f);
                var grid = new OccupancyGrid();
                for (int measure = 0; measure < 3; measure++)
                {
                    grid.MarkHit(onFace);
                }

                grid.Commit(Vector3.Zero);
                grid.Publish();
                OccupancySnapshot snapshot = grid.Snapshot;
                Assert.AreEqual(3, grid.GetCount(onFace), "k = " + k);
                Assert.IsTrue(snapshot.IsOccupied(onFace), "IsOccupied, k = " + k);
                Assert.IsTrue(snapshot.Raycast(onFace, Vector3.UnitY, 0f, out GeometryHit hit), "départ du DDA, k = " + k);
                Assert.AreEqual(0f, hit.Distance);

                // Un seul des deux voxels voisins de la face est plein, et un rayon visant son
                // centre s'arrête sur lui : plein juste après l'impact, vide juste avant.
                var below = new Vector3((k - 0.5f) * 0.1f, 0.05f, 0.75f);
                var above = new Vector3((k + 0.5f) * 0.1f, 0.05f, 0.75f);
                Assert.AreNotEqual(snapshot.IsOccupied(below), snapshot.IsOccupied(above), "k = " + k);
                Vector3 direction = Vector3.Normalize(new Vector3(0.3f, 0f, 1f));
                Vector3 target = snapshot.IsOccupied(below) ? below : above;
                Assert.IsTrue(snapshot.Raycast(target - (direction * 1.5f), direction, 5f, out hit), "k = " + k);
                Assert.IsTrue(snapshot.IsOccupied(hit.Point + (direction * 1e-3f)), "après l'impact, k = " + k);
                Assert.IsFalse(snapshot.IsOccupied(hit.Point - (direction * 1e-3f)), "avant l'impact, k = " + k);
            }
        }

        [Test]
        public void IsOccupiedAtAPoint()
        {
            OccupancySnapshot snapshot = Voxels(Center(3, 4, 5));
            Assert.IsTrue(snapshot.IsOccupied(new Vector3(0.31f, 0.49f, 0.55f)));
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(0.41f, 0.49f, 0.55f)));
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(0.31f, 0.39f, 0.55f)));
        }

        [Test]
        public void LineIsBlockedAcrossTheWallAndClearAlongIt()
        {
            OccupancySnapshot wall = Wall();
            Assert.IsFalse(wall.IsLineClear(new Vector3(0.05f, 0.05f, 1f), new Vector3(0.05f, 0.05f, 3f)));
            Assert.IsFalse(wall.IsLineClear(new Vector3(0.05f, 0.05f, 3f), new Vector3(0.05f, 0.05f, 1f)));
            Assert.IsFalse(wall.IsLineClear(new Vector3(-1.5f, 0.3f, 1f), new Vector3(1.2f, -0.7f, 2.6f)));
            Assert.IsTrue(wall.IsLineClear(new Vector3(-1.5f, 0.05f, 1.95f), new Vector3(1.5f, 0.05f, 1.95f)));
            Assert.IsTrue(wall.IsLineClear(new Vector3(-1.5f, 0.05f, 2.15f), new Vector3(1.5f, 1f, 2.15f)));
            Assert.IsTrue(wall.IsLineClear(new Vector3(0.05f, 0.05f, 0f), new Vector3(0.05f, 0.05f, 1.95f)));
        }

        [Test]
        public void LineIgnoresTwentyCentimetresAtEachEnd()
        {
            // Voxel plein en z ∈ [1 ; 1,1[ sur la ligne x = y = 0,05.
            OccupancySnapshot snapshot = Voxels(Center(0, 0, 10));
            Vector3 P(float z) => new Vector3(0.05f, 0.05f, z);

            Assert.IsFalse(snapshot.IsLineClear(P(0f), P(2f)), "voxel au milieu");
            Assert.IsTrue(snapshot.IsLineClear(P(0.91f), P(2f)), "voxel dans les 20 premiers centimètres");
            Assert.IsTrue(snapshot.IsLineClear(P(0f), P(1.19f)), "voxel dans les 20 derniers centimètres");
            Assert.IsFalse(snapshot.IsLineClear(P(0.79f), P(2f)), "voxel juste après la marge de départ");
            Assert.IsFalse(snapshot.IsLineClear(P(0f), P(1.31f)), "voxel juste avant la marge d'arrivée");
            Assert.IsTrue(snapshot.IsLineClear(P(1.05f), P(2f)), "départ dans le voxel plein");
        }

        [Test]
        public void LineShorterThanFortyCentimetresIsAlwaysClear()
        {
            OccupancySnapshot snapshot = Voxels(Center(0, 0, 10));
            Vector3 a = new Vector3(0.05f, 0.05f, 0.86f);
            Vector3 b = new Vector3(0.05f, 0.05f, 1.25f);
            Assert.IsTrue(snapshot.IsLineClear(a, b), "39 cm à travers un voxel plein");
            Assert.IsTrue(snapshot.IsLineClear(a, a));
            Assert.IsTrue(snapshot.IsOccupied(new Vector3(0.05f, 0.05f, 1.05f)), "IsOccupied sert à ces distances");
            Assert.IsFalse(snapshot.IsLineClear(a, b + new Vector3(0f, 0f, 0.02f)), "41 cm");
        }

        static float Next(Random random)
        {
            return (float)((random.NextDouble() * 2.0) - 1.0);
        }
    }
}
