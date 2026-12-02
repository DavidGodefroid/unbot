using System;
using System.Numerics;
using Game.AR.World;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Réglages, plans neutres et passage du repère de la session à celui du jeu.</summary>
    public sealed class WorldFrameTests
    {
        [Test]
        public void DefaultsAreThoseOfAppendixE()
        {
            WorldSettings settings = new WorldSettings().ValidatedCopy();
            Assert.AreEqual(0.2f, settings.NavCellSize);
            Assert.AreEqual(0.2f, settings.NavSliceMin);
            Assert.AreEqual(1.8f, settings.NavSliceMax);
            Assert.AreEqual(15f, settings.GridRadius);
            Assert.AreEqual(1f, settings.SpawnSightHeight);
            Assert.IsFalse(settings.PlaneFloorBeyondGrid, "règle au-delà de la grille : pas avant son ADR");
            Assert.AreEqual(50f, settings.PlaneFloorMaxDistance);
        }

        [Test]
        public void ValidatedCopyIsIndependentOfTheOriginal()
        {
            var settings = new WorldSettings();
            WorldSettings copy = settings.ValidatedCopy();
            settings.NavCellSize = 0.5f;
            Assert.AreNotSame(settings, copy);
            Assert.AreEqual(0.2f, copy.NavCellSize);
        }

        [Test]
        public void SettingsOutOfDomainAreRejected()
        {
            Assert.Throws<ArgumentException>(() => new WorldSettings { NavCellSize = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { NavCellSize = float.NaN }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { NavSliceMax = 0.2f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { GridRadius = float.PositiveInfinity }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { PlaneFloorMaxDistance = 10f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { FloorSearchDrop = 0.2f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { FloorMinVoxels = 0 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { PlayerSnapRadius = -1f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new WorldSettings { MaxClearance = -0.1f }.ValidatedCopy());
        }

        [Test]
        public void RectangularPlaneContainsItsBoundsOnly()
        {
            HorizontalPlane plane = HorizontalPlane.FromBounds(-1.3f, -2f, -1f, 2f, 3f);
            Assert.AreEqual(-1.3f, plane.Height);
            Assert.AreEqual(16f, plane.Area);
            Assert.IsNull(plane.Boundary);
            Assert.IsTrue(plane.Contains(0f, 0f));
            Assert.IsTrue(plane.Contains(-2f, 3f), "bord compris");
            Assert.IsFalse(plane.Contains(2.01f, 0f));
            Assert.IsFalse(plane.Contains(0f, -1.01f));
            Assert.IsFalse(plane.Contains(float.NaN, 0f));
            Assert.IsTrue(plane.ContainsRectangle(-2f, -1f, -1.8f, -0.8f));
            Assert.IsFalse(plane.ContainsRectangle(1.9f, 0f, 2.1f, 0.2f), "à cheval sur le bord");
            Assert.AreEqual(0f, HorizontalPlane.FromBounds(0f, 1f, 1f, 0f, 2f).Area, "bornes inversées");
        }

        [Test]
        public void PolygonPlaneFollowsItsBoundaryInBothWindings()
        {
            // Un L : carré de 4 × 4 privé de son quart x > 2, z > 2. Aire 12.
            var boundary = new[]
            {
                new Vector2(0f, 0f), new Vector2(4f, 0f), new Vector2(4f, 2f),
                new Vector2(2f, 2f), new Vector2(2f, 4f), new Vector2(0f, 4f),
            };
            var reversed = (Vector2[])boundary.Clone();
            Array.Reverse(reversed);
            foreach (Vector2[] vertices in new[] { boundary, reversed })
            {
                HorizontalPlane plane = HorizontalPlane.FromBoundary(0.5f, vertices);
                Assert.AreEqual(12f, plane.Area, 1e-5f);
                Assert.AreEqual(0f, plane.MinX);
                Assert.AreEqual(4f, plane.MaxZ);
                Assert.IsTrue(plane.Contains(1f, 1f));
                Assert.IsTrue(plane.Contains(3f, 1f));
                Assert.IsTrue(plane.Contains(1f, 3f));
                Assert.IsFalse(plane.Contains(3f, 3f), "dans la boîte englobante, hors du contour");
                Assert.IsFalse(plane.Contains(-0.1f, 1f));
                Assert.IsTrue(plane.ContainsRectangle(0.2f, 0.2f, 0.4f, 0.4f));
                Assert.IsFalse(plane.ContainsRectangle(1.9f, 1.9f, 2.1f, 2.1f), "un coin dans l'encoche");
            }
        }

        [Test]
        public void BoundaryNeedsThreeVertices()
        {
            Assert.Throws<ArgumentException>(() => HorizontalPlane.FromBoundary(0f, null));
            Assert.Throws<ArgumentException>(() => HorizontalPlane.FromBoundary(0f, new[] { Vector2.Zero, Vector2.One }));
        }
    }
}
