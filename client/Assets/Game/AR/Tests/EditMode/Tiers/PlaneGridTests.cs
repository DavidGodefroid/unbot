using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Grille imposée du niveau C (<see cref="OccupancyGrid.ReplaceAll"/>) et plans
    /// verticaux neutres. Sans Unity.</summary>
    public sealed class PlaneGridTests
    {
        [Test]
        public void ReplacingTheGridFillsTheGivenVoxelsAndForgetsTheOthers()
        {
            var grid = new OccupancyGrid();
            var wall = new List<Vector3>();
            for (float x = -0.95f; x < 1f; x += 0.1f)
            {
                wall.Add(new Vector3(x, 0.05f, 2.05f));
                wall.Add(new Vector3(x, 0.05f, 2.05f));
            }

            grid.ReplaceAll(wall);
            grid.Publish();
            OccupancySnapshot snapshot = grid.Snapshot;
            int version = snapshot.Version;
            Assert.AreEqual(8, grid.GetCount(new Vector3(0.05f, 0.05f, 2.05f)), "plein au plafond, sans dépendre des mesures");
            Assert.IsTrue(snapshot.IsOccupied(new Vector3(0.95f, 0.05f, 2.05f)));
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(0.05f, 0.15f, 2.05f)));
            Assert.IsFalse(snapshot.IsLineClear(new Vector3(0f, 0.05f, 0f), new Vector3(0f, 0.05f, 4f)));

            grid.MarkHit(new Vector3(0f, 1f, 1f));
            grid.ReplaceAll(new[] { new Vector3(3.05f, 0.05f, 0.05f), new Vector3(float.NaN, 0f, 0f), new Vector3(1e9f, 0f, 0f) });
            grid.Commit(Vector3.Zero);
            grid.Publish();
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(0.05f, 0.05f, 2.05f)), "plan retiré : voxels vidés");
            Assert.IsFalse(snapshot.IsOccupied(new Vector3(0f, 1f, 1f)), "mesure en attente jetée");
            Assert.IsTrue(snapshot.IsOccupied(new Vector3(3.05f, 0.05f, 0.05f)));
            Assert.Greater(snapshot.Version, version, "la navigation se reconstruira");

            grid.ReplaceAll(Array.Empty<Vector3>());
            grid.Publish();
            Assert.AreEqual(0, grid.BlockCount);
            Assert.AreEqual(0, snapshot.BlockCount);
        }

        [Test]
        public void AVerticalPlaneHasAHorizontalUnitNormalAndAtLeastThreeCorners()
        {
            VerticalPlane plane = VerticalPlane.Rectangle(new Vector3(0f, 5f, 0f), new Vector3(2f, 5f, 0f), -1f, 1f, new Vector3(0f, 0.5f, -2f));
            Assert.AreEqual(-Vector3.UnitZ, plane.Normal);
            Assert.AreEqual(4, plane.Boundary.Length);
            Assert.AreEqual(new Vector3(2f, 1f, 0f), plane.Boundary[2], "x et z des extrémités, hauteurs données");
            Assert.Throws<ArgumentException>(() => VerticalPlane.FromBoundary(Vector3.UnitY, new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }));
            Assert.Throws<ArgumentException>(() => VerticalPlane.FromBoundary(new Vector3(float.PositiveInfinity, 0f, 0f), new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }));
            Assert.Throws<ArgumentException>(() => VerticalPlane.FromBoundary(Vector3.UnitX, new[] { Vector3.Zero, Vector3.UnitY }));
        }
    }
}
