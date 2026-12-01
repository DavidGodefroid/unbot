using System;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Hauteur du sol : le plus grand niveau de plans sous la caméra, sinon les voxels.</summary>
    public sealed class FloorEstimateTests
    {
        // Caméra à l'origine de la session ; le vrai sol est 1,3 m plus bas.
        static readonly Vector3 Camera = new Vector3(0.05f, 0f, 0.05f);

        static HorizontalPlane Plane(float height, float side)
        {
            return HorizontalPlane.FromBounds(height, 0f, 0f, side, side);
        }

        [Test]
        public void LargestPlaneUnderTheCameraIsTheFloor()
        {
            var estimate = new FloorEstimate();
            HorizontalPlane[] planes = { Plane(-0.55f, 1f), Plane(-1.3f, 3f), Plane(-0.9f, 0.5f) };
            Assert.IsTrue(estimate.TryFromPlanes(planes, Camera.Y, out float height));
            Assert.AreEqual(-1.3f, height, 1e-6f);
        }

        [Test]
        public void PlanesAboveOrLevelWithTheCameraAreNotTheFloor()
        {
            var estimate = new FloorEstimate();

            // Un plafond immense, une étagère à hauteur de téléphone, un petit sol.
            HorizontalPlane[] planes = { Plane(1.2f, 10f), Plane(-0.1f, 4f), Plane(-1.3f, 1f) };
            Assert.IsTrue(estimate.TryFromPlanes(planes, Camera.Y, out float height));
            Assert.AreEqual(-1.3f, height, 1e-6f);
            Assert.IsFalse(estimate.TryFromPlanes(new[] { Plane(1.2f, 10f), Plane(-0.29f, 4f) }, Camera.Y, out _));

            // « Sous la caméra » suit la caméra : tenue plus haut, l'étagère devient candidate.
            Assert.IsTrue(estimate.TryFromPlanes(planes, 0.5f, out height));
            Assert.AreEqual(-0.1f, height, 1e-6f);
        }

        [Test]
        public void FloorSeenInSeveralPiecesBeatsOneLargerTable()
        {
            var estimate = new FloorEstimate();

            // Table de 4 m² ; sol vu en trois morceaux de 2 m², à 4 cm près les uns des autres.
            HorizontalPlane[] planes =
            {
                Plane(-0.55f, 2f),
                HorizontalPlane.FromBounds(-1.32f, 0f, 0f, 2f, 1f),
                HorizontalPlane.FromBounds(-1.30f, 3f, 0f, 5f, 1f),
                HorizontalPlane.FromBounds(-1.28f, 0f, 3f, 1f, 5f),
            };
            Assert.IsTrue(estimate.TryFromPlanes(planes, Camera.Y, out float height));
            Assert.AreEqual(-1.3f, height, 1e-5f, "moyenne pondérée par l'aire");

            // Hors tolérance, les morceaux ne s'additionnent plus : la table l'emporte.
            planes[1] = HorizontalPlane.FromBounds(-1.5f, 0f, 0f, 2f, 1f);
            planes[3] = HorizontalPlane.FromBounds(-1.1f, 0f, 3f, 1f, 5f);
            Assert.IsTrue(estimate.TryFromPlanes(planes, Camera.Y, out height));
            Assert.AreEqual(-0.55f, height, 1e-6f);
        }

        [Test]
        public void EqualLevelsGoToTheLowestAndNoPlaneGivesNothing()
        {
            var estimate = new FloorEstimate();
            Assert.IsTrue(estimate.TryFromPlanes(new[] { Plane(-0.6f, 2f), Plane(-1.3f, 2f) }, Camera.Y, out float height));
            Assert.AreEqual(-1.3f, height, 1e-6f);
            Assert.IsTrue(estimate.TryFromPlanes(new[] { Plane(-1.3f, 2f), Plane(-0.6f, 2f) }, Camera.Y, out height));
            Assert.AreEqual(-1.3f, height, 1e-6f);
            Assert.IsFalse(estimate.TryFromPlanes(null, Camera.Y, out _));
            Assert.IsFalse(estimate.TryFromPlanes(Array.Empty<HorizontalPlane>(), Camera.Y, out _));
            Assert.IsFalse(estimate.TryFromPlanes(new[] { HorizontalPlane.FromBounds(-1.3f, 0f, 0f, 0f, 5f) }, Camera.Y, out _), "aire nulle");
        }

        [Test]
        public void WithoutPlaneTheMostPopulatedVoxelLayerIsTheFloor()
        {
            var grid = new OccupancyGrid();
            var estimate = new FloorEstimate();
            Assert.IsFalse(estimate.TryEstimate(null, grid.Snapshot, Camera, out _), "grille vide");
            Assert.IsFalse(estimate.TryEstimate(null, null, Camera, out _));

            // Sol de 2 × 2 m mesuré dans la couche [-1,4 ; -1,3[, table de 1 × 1 m plus haut.
            WorldTestKit.FillFloor(grid, -1.3f, -1f, -1f, 1f, 1f);
            WorldTestKit.FillFloor(grid, -0.5f, 0f, 0f, 1f, 1f);
            Assert.IsTrue(estimate.TryEstimate(null, grid.Snapshot, Camera, out float height));
            Assert.AreEqual(-1.35f, height, 1e-4f, "centre de la couche : précision d'un demi-voxel");

            // Mesuré à cheval sur deux couches, le sol est à leur limite commune.
            WorldTestKit.FillFloor(grid, -1.2f, -1f, -1f, 1f, 1f);
            Assert.IsTrue(estimate.TryFromVoxels(grid.Snapshot, Camera, out height));
            Assert.AreEqual(-1.3f, height, 1e-4f);

            // Un plan, dès qu'il existe, passe avant les voxels.
            Assert.IsTrue(estimate.TryEstimate(new[] { Plane(-1.27f, 2f) }, grid.Snapshot, Camera, out height));
            Assert.AreEqual(-1.27f, height, 1e-6f);
            Assert.IsFalse(estimate.TryFromVoxels(grid.Snapshot, new Vector3(float.NaN, 0f, 0f), out _));
        }

        [Test]
        public void VoxelFallbackIgnoresWhatIsTooSmallTooFarOrTooHigh()
        {
            var grid = new OccupancyGrid();
            var estimate = new FloorEstimate();

            // 0,9 × 1 m : 90 voxels, sous le minimum de 100.
            WorldTestKit.FillFloor(grid, -1.3f, 0f, 0f, 0.9f, 1f);
            Assert.IsFalse(estimate.TryFromVoxels(grid.Snapshot, Camera, out _));
            Assert.IsTrue(new FloorEstimate(new WorldSettings { FloorMinVoxels = 90 }).TryFromVoxels(grid.Snapshot, Camera, out _));

            // Une grande surface à 6 m de la caméra, ou à moins de 30 cm sous elle, ne compte pas.
            WorldTestKit.FillFloor(grid, -1f, 6f, 6f, 9f, 9f);
            WorldTestKit.FillFloor(grid, -0.2f, -2f, -2f, 2f, 2f);
            Assert.IsFalse(estimate.TryFromVoxels(grid.Snapshot, Camera, out _));

            // Plus bas que la profondeur de recherche (2,5 m) : ignoré aussi.
            WorldTestKit.FillFloor(grid, -2.7f, -2f, -2f, 2f, 2f);
            Assert.IsFalse(estimate.TryFromVoxels(grid.Snapshot, Camera, out _));
            Assert.IsTrue(estimate.TryFromVoxels(grid.Snapshot, Camera + new Vector3(0f, -0.4f, 0f), out float height));
            Assert.AreEqual(-2.75f, height, 1e-4f);
        }
    }
}
