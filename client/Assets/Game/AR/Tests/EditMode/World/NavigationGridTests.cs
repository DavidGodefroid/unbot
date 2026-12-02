using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Grille de navigation : sol détecté, tranche de 0,2 à 1,8 m, dégagement, portée.</summary>
    public sealed class NavigationGridTests
    {
        const float Floor = WorldTestKit.Floor;

        /// <summary>Un voxel plein de 10 cm dont le bas est à <paramref name="height"/> au-dessus du sol.</summary>
        static void Obstacle(OccupancyGrid grid, float x, float z, float height)
        {
            WorldTestKit.FillOnFloor(grid, new Vector3(x, height, z), new Vector3(x + 0.1f, height + 0.1f, z + 0.1f));
        }

        [Test]
        public void CellsEntirelyOnTheFloorPlaneAreFree()
        {
            // Plan de 2 × 1,1 m : la dernière rangée de cases n'est couverte qu'à moitié.
            NavigationGrid grid = WorldTestKit.Navigation(new OccupancyGrid(), -1f, 0f, 1f, 1.1f);
            Assert.AreEqual(0.2f, grid.CellSize);
            Assert.AreEqual(Floor, grid.FloorHeight);
            Assert.IsTrue(grid.IsFree(-5, 0), "case [-1 ; -0,8[, coordonnées négatives");
            Assert.IsTrue(grid.IsFree(4, 4));
            Assert.IsFalse(grid.IsFree(5, 0), "hors du plan");
            Assert.IsFalse(grid.IsFree(-6, 0));
            Assert.IsFalse(grid.IsFree(0, 5), "case à cheval sur le bord du plan");
            Assert.IsFalse(grid.IsFree(0, -1));
            Assert.IsTrue(grid.IsWalkable(-0.01f, 0.01f));
            Assert.IsTrue(grid.IsWalkable(-0.99f, 0.99f));
            Assert.IsFalse(grid.IsWalkable(-1.01f, 0.5f));
            Assert.IsFalse(grid.IsWalkable(float.NaN, 0.5f));
            Assert.AreEqual(10 * 5 * 0.04f, grid.DetectedFloorArea, 1e-4f);
            Assert.AreEqual(-1, grid.Coord(-0.01f));
            Assert.AreEqual(0, grid.Coord(0.19f));
        }

        [Test]
        public void OnlyPlanesAtFloorLevelAreFloor()
        {
            var occupancy = new OccupancyGrid();
            var grid = new NavigationGrid();
            HorizontalPlane[] planes =
            {
                HorizontalPlane.FromBounds(Floor + 0.04f, 0f, 0f, 1f, 1f),
                HorizontalPlane.FromBounds(Floor + 0.75f, 2f, 0f, 3f, 1f),
                HorizontalPlane.FromBoundary(Floor, new[] { new Vector2(4f, 0f), new Vector2(5f, 0f), new Vector2(4f, 1f) }),
            };
            grid.Build(occupancy.Snapshot, planes, Floor, Vector3.Zero);
            Assert.IsTrue(grid.IsWalkable(0.5f, 0.5f), "à 4 cm du sol : même niveau");
            Assert.IsFalse(grid.IsWalkable(2.5f, 0.5f), "une table n'est pas le sol");
            Assert.IsTrue(grid.IsWalkable(4.1f, 0.1f), "dans le triangle");
            Assert.IsFalse(grid.IsWalkable(4.9f, 0.9f), "dans sa boîte englobante seulement");
            Assert.IsFalse(grid.IsWalkable(4.5f, 0.5f), "case coupée par l'hypoténuse");
        }
    }
}
