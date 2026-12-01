using System;
using System.Numerics;
using Game.AR.Occupancy;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Filtrage et parcours de l'intégration, sur des images construites à la main.</summary>
    public sealed class OccupancyIntegrationTests
    {
        static readonly Pose Identity = new Pose(new Vector3(0.05f, 0.05f, 0.05f), Quaternion.Identity);

        /// <summary>Image d'un seul pixel, visé le long de l'axe optique.</summary>
        static DepthFrame Pixel(float depth, DepthConfidence confidence, Pose pose)
        {
            return new DepthFrame(new[] { depth }, new[] { (byte)confidence }, 1, 1, 1f, 1f, 0.5f, 0.5f, pose);
        }

        static Vector3 OnAxis(float z)
        {
            return Identity.Position + new Vector3(0f, 0f, z);
        }

        static int CountAfter(float depth, DepthConfidence confidence)
        {
            var grid = new OccupancyGrid();
            grid.Integrate(Pixel(depth, confidence, Identity));
            return grid.GetCount(OnAxis(depth));
        }

        [Test]
        public void LowConfidenceIsIgnored()
        {
            Assert.AreEqual(0, CountAfter(2f, DepthConfidence.Low));
            Assert.AreEqual(1, CountAfter(2f, DepthConfidence.Medium));
            Assert.AreEqual(1, CountAfter(2f, DepthConfidence.High));
        }

        [Test]
        public void MissingConfidenceArrayKeepsEveryMeasure()
        {
            var grid = new OccupancyGrid();
            grid.Integrate(new DepthFrame(new[] { 2f }, null, 1, 1, 1f, 1f, 0.5f, 0.5f, Identity));
            Assert.AreEqual(1, grid.GetCount(OnAxis(2f)));
        }

        [Test]
        public void DepthOutsideThirtyCentimetresToEightMetresIsIgnored()
        {
            Assert.AreEqual(0, CountAfter(0.29f, DepthConfidence.High));
            Assert.AreEqual(1, CountAfter(0.3f, DepthConfidence.High));
            Assert.AreEqual(1, CountAfter(8f, DepthConfidence.High));
            Assert.AreEqual(0, CountAfter(8.01f, DepthConfidence.High));
            Assert.AreEqual(0, CountAfter(0f, DepthConfidence.High));
            Assert.AreEqual(0, CountAfter(-1f, DepthConfidence.High));
            Assert.AreEqual(0, CountAfter(float.NaN, DepthConfidence.High));
            Assert.AreEqual(0, CountAfter(float.PositiveInfinity, DepthConfidence.High));
        }

        [Test]
        public void MeasureIsReprojectedWithPoseAndIntrinsics()
        {
            // Image 4 × 2, un seul pixel valide en (u = 3, v = 0) : à droite et en haut du centre.
            // fx = fy = 2, centre (2 ; 1) : rayon ((3,5 - 2) / 2 ; -(0,5 - 1) / 2 ; 1) = (0,75 ; 0,25 ; 1).
            var depth = new float[8];
            depth[3] = 2f;
            var grid = new OccupancyGrid();
            grid.Integrate(new DepthFrame(depth, null, 4, 2, 2f, 2f, 2f, 1f, Identity));
            Assert.AreEqual(1, grid.GetCount(Identity.Position + new Vector3(1.5f, 0.5f, 2f)));
            Assert.AreEqual(1, grid.BlockCount);

            // Même image, caméra tournée d'un quart de tour vers la droite (+Z devient +X, +X
            // devient -Z) et déplacée.
            var turned = new Pose(new Vector3(-3.05f, 1.05f, 4.05f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
            grid = new OccupancyGrid();
            grid.Integrate(new DepthFrame(depth, null, 4, 2, 2f, 2f, 2f, 1f, turned));
            Assert.AreEqual(1, grid.GetCount(turned.Position + new Vector3(2f, 0.5f, -1.5f)));
        }

        [Test]
        public void RayIsCarvedUpToFifteenCentimetresBeforeTheMeasure()
        {
            var grid = new OccupancyGrid();
            float[] filled = { 0f, 0.5f, 1.7f, 1.8f, 1.9f };
            for (int image = 0; image < 3; image++)
            {
                foreach (float z in filled)
                {
                    grid.MarkHit(OnAxis(z));
                }

                grid.Commit(Vector3.Zero);
            }

            // Mesure à 1,91 m : le parcours s'arrête à 1,76 m.
            grid.Integrate(Pixel(1.91f, DepthConfidence.High, Identity));
            Assert.AreEqual(2, grid.GetCount(OnAxis(0f)), "voxel de la caméra");
            Assert.AreEqual(2, grid.GetCount(OnAxis(0.5f)));
            Assert.AreEqual(2, grid.GetCount(OnAxis(1.7f)), "dernier voxel traversé");
            Assert.AreEqual(3, grid.GetCount(OnAxis(1.8f)), "dans la marge de 15 cm : intact");
            Assert.AreEqual(4, grid.GetCount(OnAxis(1.9f)), "voxel touché");
            Assert.AreEqual(0, grid.GetCount(OnAxis(2f)), "rien derrière la mesure");
        }

        [Test]
        public void FullVoxelIsEmptiedBySixRaysPassingBehindIt()
        {
            // Compteur au plafond 8, plein jusqu'à 3 : il faut 8 - 3 + 1 = 6 rayons traversants.
            var grid = new OccupancyGrid();
            for (int image = 0; image < 10; image++)
            {
                grid.Integrate(Pixel(2f, DepthConfidence.High, Identity));
            }

            grid.Publish();
            Assert.AreEqual(8, grid.GetCount(OnAxis(2f)));
            for (int ray = 1; ray <= 6; ray++)
            {
                Assert.IsTrue(grid.Snapshot.IsOccupied(OnAxis(2f)), "encore plein avant le rayon " + ray);
                grid.Integrate(Pixel(3f, DepthConfidence.High, Identity));
                grid.Publish();
                Assert.AreEqual(8 - ray, grid.GetCount(OnAxis(2f)));
            }

            Assert.IsFalse(grid.Snapshot.IsOccupied(OnAxis(2f)));
        }

        [Test]
        public void ImageIsSampledOnAnEightyBySixtyGrid()
        {
            // Image 160 × 120 : les échantillons tombent sur les pixels impairs. Une image valide
            // seulement sur les pixels pairs n'apporte rien ; valide sur les impairs, 4 800 mesures.
            const int Width = 160;
            const int Height = 120;
            var even = new float[Width * Height];
            var odd = new float[Width * Height];
            for (int v = 0; v < Height; v++)
            {
                for (int u = 0; u < Width; u++)
                {
                    bool isOdd = (u % 2 == 1) && (v % 2 == 1);
                    even[(v * Width) + u] = isOdd ? 0f : 2f;
                    odd[(v * Width) + u] = isOdd ? 2f : 0f;
                }
            }

            // Focale choisie pour que deux échantillons voisins soient à 10 cm l'un de l'autre à
            // 2 m : chaque échantillon touche son propre voxel.
            var settings = new OccupancySettings { CounterMax = 1, FullThreshold = 1 };
            var grid = new OccupancyGrid(settings);
            grid.Integrate(new DepthFrame(even, null, Width, Height, 40f, 40f, 80f, 60f, Identity));
            Assert.AreEqual(0, grid.BlockCount);
            grid.Integrate(new DepthFrame(odd, null, Width, Height, 40f, 40f, 80f, 60f, Identity));
            grid.Publish();
            var voxels = new System.Collections.Generic.List<VoxelIndex>();
            Assert.AreEqual(80 * 60, grid.Snapshot.CopyFullVoxels(float.NegativeInfinity, float.PositiveInfinity, voxels));
        }

        [Test]
        public void ImageSmallerThanTheSampleGridIsReadPixelByPixel()
        {
            var depth = new float[6];
            for (int n = 0; n < depth.Length; n++)
            {
                depth[n] = 2f;
            }

            var grid = new OccupancyGrid(new OccupancySettings { CounterMax = 1, FullThreshold = 1 });
            grid.Integrate(new DepthFrame(depth, null, 3, 2, 2f, 2f, 1.5f, 1f, Identity));
            grid.Publish();
            var voxels = new System.Collections.Generic.List<VoxelIndex>();
            Assert.AreEqual(6, grid.Snapshot.CopyFullVoxels(float.NegativeInfinity, float.PositiveInfinity, voxels));
        }

        [Test]
        public void BlocksFarFromTheCameraAreRemovedWhenThePlayerMoves()
        {
            var grid = new OccupancyGrid();
            grid.Integrate(Pixel(2f, DepthConfidence.High, Identity));
            Assert.AreEqual(1, grid.GetCount(OnAxis(2f)));
            var moved = new Pose(Identity.Position + new Vector3(18f, 0f, 0f), Quaternion.Identity);
            grid.Integrate(Pixel(2f, DepthConfidence.High, moved));
            Assert.AreEqual(0, grid.GetCount(OnAxis(2f)));
            Assert.AreEqual(1, grid.GetCount(moved.Position + new Vector3(0f, 0f, 2f)));
            Assert.AreEqual(1, grid.BlockCount);
        }

        [Test]
        public void IncoherentFrameIsRejectedAndNonFinitePoseIsIgnored()
        {
            var grid = new OccupancyGrid();
            var depth = new float[4];
            Assert.Throws<ArgumentException>(() => grid.Integrate(new DepthFrame(null, null, 2, 2, 1f, 1f, 1f, 1f, Identity)));
            Assert.Throws<ArgumentException>(() => grid.Integrate(new DepthFrame(depth, null, 3, 2, 1f, 1f, 1f, 1f, Identity)));
            Assert.Throws<ArgumentException>(() => grid.Integrate(new DepthFrame(depth, new byte[3], 2, 2, 1f, 1f, 1f, 1f, Identity)));
            Assert.Throws<ArgumentException>(() => grid.Integrate(new DepthFrame(depth, null, 2, 2, 0f, 1f, 1f, 1f, Identity)));
            Assert.Throws<ArgumentException>(() => grid.Integrate(new DepthFrame(depth, null, 2, 2, 1f, float.NaN, 1f, 1f, Identity)));
            Assert.Throws<ArgumentException>(() => grid.Integrate(new DepthFrame(depth, null, 0, 2, 1f, 1f, 1f, 1f, Identity)));

            grid.Integrate(Pixel(2f, DepthConfidence.High, new Pose(new Vector3(float.NaN, 0f, 0f), Quaternion.Identity)));
            grid.Integrate(Pixel(2f, DepthConfidence.High, new Pose(Vector3.Zero, new Quaternion(float.NaN, 0f, 0f, 1f))));
            Assert.AreEqual(0, grid.BlockCount);
        }

        [Test]
        public void ImagePoseTurnsTheSensorImageIntoTheDisplayFrame()
        {
            // Caméra tournée d'un quart de tour vers la droite : son +Z est le +X du monde, son +X le -Z.
            var camera = new Pose(new Vector3(1f, 2f, 3f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));

            Pose same = DepthFrame.ImagePoseFromCamera(camera, 0);
            AssertAxes(same, new Vector3(0f, 0f, -1f), Vector3.UnitY, Vector3.UnitX);
            Assert.AreEqual(camera.Position, same.Position);

            // Portrait : la droite de l'image est le bas de l'écran, son haut la droite de l'écran.
            AssertAxes(DepthFrame.ImagePoseFromCamera(camera, 1), -Vector3.UnitY, new Vector3(0f, 0f, -1f), Vector3.UnitX);
            AssertAxes(DepthFrame.ImagePoseFromCamera(camera, 2), new Vector3(0f, 0f, 1f), -Vector3.UnitY, Vector3.UnitX);
            AssertAxes(DepthFrame.ImagePoseFromCamera(camera, 3), Vector3.UnitY, new Vector3(0f, 0f, 1f), Vector3.UnitX);
        }

        static void AssertAxes(Pose pose, Vector3 right, Vector3 up, Vector3 forward)
        {
            Assert.That(Vector3.Distance(Vector3.Transform(Vector3.UnitX, pose.Rotation), right), Is.LessThan(1e-5f), "droite");
            Assert.That(Vector3.Distance(Vector3.Transform(Vector3.UnitY, pose.Rotation), up), Is.LessThan(1e-5f), "haut");
            Assert.That(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, pose.Rotation), forward), Is.LessThan(1e-5f), "avant");
        }
    }
}
