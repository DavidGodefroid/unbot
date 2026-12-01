using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Surface jouable : cases libres reliées à la case du joueur par leurs côtés.</summary>
    public sealed class PlayableZoneTests
    {
        const float Cell = 0.04f;

        /// <summary>Mur de voxels de 2 m de haut, bornes en X et Z dans le repère du jeu.</summary>
        static void Wall(OccupancyGrid grid, float minX, float minZ, float maxX, float maxZ)
        {
            WorldTestKit.FillOnFloor(grid, new Vector3(minX, 0f, minZ), new Vector3(maxX, 2f, maxZ));
        }

        [Test]
        public void OpenFloorIsEntirelyPlayable()
        {
            NavigationGrid grid = WorldTestKit.Navigation(new OccupancyGrid(), -1f, -1f, 1f, 1f);
            var zone = new PlayableZone();
            Assert.AreEqual(0f, zone.Area);
            Assert.IsFalse(zone.Contains(0, 0), "vide avant le premier calcul");
            zone.Fill(grid, -0.5f, 0.5f, 0f);
            Assert.AreEqual(100, zone.CellCount);
            Assert.AreEqual(4f, zone.Area, 1e-4f);
            Assert.IsTrue(zone.Contains(-5, -5));
            Assert.IsTrue(zone.Contains(4, 4));
            Assert.IsFalse(zone.Contains(5, 0));
            Assert.IsFalse(zone.Contains(1000, -1000));
        }

        [Test]
        public void ClosedAreaIsNotCounted()
        {
            // Sol de 4 × 2 m coupé en deux par un mur : 10 colonnes de cases à gauche, 9 à droite.
            var occupancy = new OccupancyGrid();
            Wall(occupancy, 2f, 0f, 2.1f, 2f);
            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 4f, 2f);
            var zone = new PlayableZone();
            zone.Fill(grid, 0.5f, 0.5f, 0f);
            Assert.AreEqual(100 * Cell, zone.Area, 1e-4f);
            Assert.IsTrue(zone.Contains(9, 9));
            Assert.IsFalse(zone.Contains(10, 5), "le mur");
            Assert.IsFalse(zone.Contains(11, 5), "derrière le mur : libre mais pas relié");
            Assert.IsTrue(grid.IsFree(11, 5));

            zone.Fill(grid, 3.5f, 0.5f, 0f);
            Assert.AreEqual(90 * Cell, zone.Area, 1e-4f);
            Assert.IsFalse(zone.Contains(9, 9));

            // Une porte d'une case dans le mur relie les deux moitiés.
            WorldTestKit.Empty(occupancy, new Vector3(2f, WorldTestKit.Floor, 1f), new Vector3(2.1f, WorldTestKit.Floor + 2f, 1.2f));
            grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 4f, 2f);
            zone.Fill(grid, 0.5f, 0.5f, 0f);
            Assert.AreEqual(191 * Cell, zone.Area, 1e-4f);
        }

        [Test]
        public void DiagonalGapDoesNotConnect()
        {
            // Coin fermé par deux murs qui ne se touchent que par un angle : la case (9 ; 4) du
            // coin et la case (10 ; 5) du dehors sont libres et voisines en diagonale seulement.
            var occupancy = new OccupancyGrid();
            Wall(occupancy, 2f, 0f, 2.1f, 1f);
            Wall(occupancy, 0f, 1f, 2f, 1.1f);
            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 4f, 2f);
            Assert.IsTrue(grid.IsFree(9, 4));
            Assert.IsTrue(grid.IsFree(10, 5));
            Assert.IsFalse(grid.IsFree(10, 4));
            Assert.IsFalse(grid.IsFree(9, 5));

            var zone = new PlayableZone();
            zone.Fill(grid, 0.5f, 0.5f, 0f);
            Assert.AreEqual(50, zone.CellCount);
            Assert.IsFalse(zone.Contains(10, 5));
            zone.Fill(grid, 3.5f, 1.5f, 0f);
            Assert.AreEqual(200 - 15 - 50, zone.CellCount);
            Assert.IsFalse(zone.Contains(9, 4));
        }

        [Test]
        public void PlayerOverAnObstacleStartsFromTheNearestFreeCellWithinReach()
        {
            // Table de 0,6 × 0,6 m : cases 5 à 7. Le téléphone est tenu au-dessus de son bord.
            var occupancy = new OccupancyGrid();
            WorldTestKit.FillOnFloor(occupancy, new Vector3(1f, 0.6f, 1f), new Vector3(1.6f, 0.7f, 1.6f));
            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 3f, 3f);
            var zone = new PlayableZone();
            zone.Fill(grid, 1.05f, 1.3f, 0f);
            Assert.AreEqual(0, zone.CellCount, "strict, comme FakeWorldGeometry");
            zone.Fill(grid, 1.05f, 1.3f, 0.6f);
            Assert.AreEqual(225 - 9, zone.CellCount);

            // Au milieu de la table, la case libre la plus proche est à 0,4 m : hors de portée à 0,3 m.
            zone.Fill(grid, 1.3f, 1.3f, 0.3f);
            Assert.AreEqual(0, zone.CellCount);
            zone.Fill(grid, 1.3f, 1.3f, 0.45f);
            Assert.AreEqual(216, zone.CellCount);
        }

        [Test]
        public void PlayerOffTheFloorHasNoZone()
        {
            NavigationGrid grid = WorldTestKit.Navigation(new OccupancyGrid(), 0f, 0f, 1f, 1f);
            var zone = new PlayableZone();
            zone.Fill(grid, 0.5f, 0.5f, 0.6f);
            Assert.AreEqual(25, zone.CellCount);
            zone.Fill(grid, 5f, 5f, 0.6f);
            Assert.AreEqual(0, zone.CellCount, "un calcul remplace le précédent");
            Assert.IsFalse(zone.Contains(2, 2));
            zone.Fill(grid, float.NaN, 0.5f, 0.6f);
            Assert.AreEqual(0f, zone.Area);
            zone.Fill(new NavigationGrid(), 0.5f, 0.5f, 0.6f);
            Assert.AreEqual(0f, zone.Area, "grille jamais construite");
        }
    }
}
