using System;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Grille de navigation : tranche de 0,2 à 1,8 m, dégagement, sol mesuré, portée.</summary>
    public sealed class NavigationGridObstacleTests
    {
        const float Floor = WorldTestKit.Floor;

        /// <summary>Un voxel plein de 10 cm dont le bas est à <paramref name="height"/> au-dessus du sol.</summary>
        static void Obstacle(OccupancyGrid grid, float x, float z, float height)
        {
            WorldTestKit.FillOnFloor(grid, new Vector3(x, height, z), new Vector3(x + 0.1f, height + 0.1f, z + 0.1f));
        }

        [Test]
        public void ObstacleBlocksItsCellOnlyBetweenTwentyCentimetresAndOneMetreEighty()
        {
            var occupancy = new OccupancyGrid();
            Obstacle(occupancy, 0.2f, 0.2f, 0.1f);
            Obstacle(occupancy, 0.6f, 0.2f, 0.2f);
            Obstacle(occupancy, 1.0f, 0.2f, 1.0f);
            Obstacle(occupancy, 1.4f, 0.2f, 1.7f);
            Obstacle(occupancy, 1.8f, 0.2f, 1.8f);
            Obstacle(occupancy, 2.2f, 0.2f, 2.4f);
            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 3f, 1f);

            Assert.IsTrue(grid.IsWalkable(0.25f, 0.25f), "seuil de porte, plinthe : sous 20 cm");
            Assert.IsFalse(grid.IsWalkable(0.65f, 0.25f), "à 20 cm");
            Assert.IsFalse(grid.IsWalkable(1.05f, 0.25f), "à 1 m");
            Assert.IsFalse(grid.IsWalkable(1.45f, 0.25f), "à 1,70 m : un robot de 1,8 m ne passe pas");
            Assert.IsTrue(grid.IsWalkable(1.85f, 0.25f), "à 1,80 m : au-dessus de la tranche");
            Assert.IsTrue(grid.IsWalkable(2.25f, 0.25f), "linteau, plafond");

            // Seule la case du voxel est bloquée ; elle reste un sol détecté.
            Assert.IsTrue(grid.HasObstacle(3, 1));
            Assert.IsTrue(grid.IsOnFloor(3, 1));
            Assert.IsTrue(grid.IsWalkable(0.5f, 0.25f));
            Assert.IsTrue(grid.IsWalkable(0.85f, 0.25f));
            Assert.IsTrue(grid.IsWalkable(0.65f, 0.45f));
            Assert.IsFalse(grid.HasObstacle(1, 1), "sous la tranche : pas un obstacle");
            Assert.AreEqual(15 * 5 * 0.04f, grid.DetectedFloorArea, 1e-4f);
        }

        /// <summary>Objets de hauteurs <paramref name="heights"/> posés sur un sol à
        /// <paramref name="floor"/> (repère de la session), chacun remplissant tous les voxels
        /// qu'il touche. Compte les objets dont la case est bloquée côté AR et libre dans la
        /// référence (<paramref name="extra"/>), et l'inverse (<paramref name="missing"/>).</summary>
        static void CompareLowObjects(float floor, float[] heights, out int extra, out int missing)
        {
            var occupancy = new OccupancyGrid();
            var reference = new FakeWorldGeometry(0f, 0f, 2f * heights.Length, 1f);
            for (int n = 0; n < heights.Length; n++)
            {
                float x = (2f * n) + 0.4f;
                reference.AddBox(new Vector3(x, 0f, 0.4f), new Vector3(x + 0.2f, heights[n], 0.6f));
                int bottom = (int)MathF.Floor(floor / 0.1f);
                int top = (int)MathF.Ceiling((floor + heights[n]) / 0.1f);
                WorldTestKit.Fill(occupancy, new Vector3(x, bottom * 0.1f, 0.4f), new Vector3(x + 0.2f, top * 0.1f, 0.6f));
            }

            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 2f * heights.Length, 1f, null, floor);
            extra = 0;
            missing = 0;
            for (int n = 0; n < heights.Length; n++)
            {
                var center = new Vector3((2f * n) + 0.5f, 0f, 0.5f);
                bool expected = reference.IsWalkable(center);
                Assert.AreEqual(heights[n] <= 0.2f, expected, "référence, objet de " + heights[n]);
                bool actual = grid.IsWalkable(center.X, center.Z);
                extra += expected && !actual ? 1 : 0;
                missing += !expected && actual ? 1 : 0;
            }
        }

        // Règle retenue (annexe E, ADR 0004 amendée) : tout voxel plein qui mord sur la tranche
        // est un obstacle. Avec des voxels de 10 cm, un objet de 10 cm au plus ne bloque jamais
        // sa case et un objet de plus de 20 cm la bloque toujours, quelle que soit la hauteur
        // du sol dans ses voxels. Avant, seul le centre du voxel comptait : un objet de 21 à
        // 25 cm laissait sa case libre une fois sur cinq, et un robot le traversait.
        [Test]
        public void LowObjectBlocksItsCellExactlyAsInTheReferenceOutsideTheQuantization()
        {
            float[] heights = { 0.05f, 0.1f, 0.21f, 0.26f, 0.3f, 0.5f };
            for (int k = 0; k < 10; k++)
            {
                float floor = -1.3f - (0.01f * k) - 0.003f;
                CompareLowObjects(floor, heights, out int extra, out int missing);
                Assert.AreEqual(0, extra, $"objet bas qui bloque sa case, sol à {floor} m");
                Assert.AreEqual(0, missing, $"objet haut qui ne bloque pas sa case, sol à {floor} m");
            }
        }

        // Mesuré sur dix hauteurs de sol : objets de 21 à 25 cm (50 cas), aucune case laissée
        // libre (10 avec la règle du centre du voxel) ; objets de 11 à 20 cm (100 cas), 55 cases
        // bloquées que la référence laisse libres (15 sur les 60 cas de 15 à 20 cm avec la règle
        // du centre, 45 maintenant). L'erreur, de 10 cm au plus, est toute du côté prudent.
        [Test]
        public void ObjectsAboveTwentyCentimetresAlwaysBlockAndLowerOnesMayBlock()
        {
            float[] low = { 0.11f, 0.12f, 0.13f, 0.14f, 0.15f, 0.16f, 0.17f, 0.18f, 0.19f, 0.2f };
            float[] high = { 0.21f, 0.22f, 0.23f, 0.24f, 0.25f };
            int extra = 0;
            int missing = 0;
            for (int k = 0; k < 10; k++)
            {
                float floor = -1.3f - (0.01f * k) - 0.003f;
                CompareLowObjects(floor, low, out int e, out int m);
                Assert.AreEqual(0, m);
                extra += e;
                CompareLowObjects(floor, high, out e, out m);
                Assert.AreEqual(0, e);
                missing += m;
            }

            Console.WriteLine($"objets de 11 à 20 cm qui bloquent leur case : {extra} sur 100 ; objets de 21 à 25 cm qui ne la bloquent pas : {missing} sur 50");
            Assert.AreEqual(0, missing, "un objet de plus de 20 cm laissé libre");
            Assert.LessOrEqual(extra, 55);
        }

        [Test]
        public void SliceFollowsTheFloorHeightAndNegativeCellsRoundDown()
        {
            // Même voxel, deux sols : à 1 m du premier, sous le second.
            var occupancy = new OccupancyGrid();
            WorldTestKit.Fill(occupancy, new Vector3(-0.1f, -0.3f, -0.3f), new Vector3(0f, -0.2f, -0.2f));
            NavigationGrid low = WorldTestKit.Navigation(occupancy, -1f, -1f, 1f, 1f, null, -1.3f);
            Assert.IsFalse(low.IsFree(-1, -2), "le voxel [-0,1 ; 0[ est dans la case -1, pas dans la case 0");
            Assert.IsTrue(low.IsFree(0, -2));
            Assert.IsTrue(low.IsFree(-1, -1));
            Assert.IsTrue(low.IsFree(-2, -2));
            NavigationGrid high = WorldTestKit.Navigation(occupancy, -1f, -1f, 1f, 1f, null, -0.25f);
            Assert.IsTrue(high.IsFree(-1, -2));
        }

        [Test]
        public void WallOutsideTheFloorIsAnObstacleButNotFloor()
        {
            var occupancy = new OccupancyGrid();
            WorldTestKit.FillOnFloor(occupancy, new Vector3(-0.2f, 0f, 0f), new Vector3(0f, 2.5f, 1f));
            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 2f, 1f, new WorldSettings { VoxelFloorSupport = false });
            Assert.IsTrue(grid.HasObstacle(-1, 2));
            Assert.IsFalse(grid.IsOnFloor(-1, 2));
            Assert.IsFalse(grid.IsFree(-1, 2));
            Assert.IsTrue(grid.IsFree(0, 2));
            Assert.AreEqual(10 * 5 * 0.04f, grid.DetectedFloorArea, 1e-4f);
        }

        [Test]
        public void ClearanceIsTheDistanceToTheNearestFullVoxelOfTheSlice()
        {
            var occupancy = new OccupancyGrid();
            Obstacle(occupancy, 1.0f, 1.0f, 1.0f);
            Obstacle(occupancy, 3.0f, 1.0f, 0.1f);
            NavigationGrid grid = WorldTestKit.Navigation(occupancy, 0f, 0f, 4f, 2f);

            // Centre de la case (2 ; 5) : (0,5 ; 1,1). Le voxel couvre [1 ; 1,1] en X : 0,5 m.
            Assert.IsTrue(grid.HasClearance(2, 5, 0.49f));
            Assert.IsFalse(grid.HasClearance(2, 5, 0.51f));
            Assert.IsFalse(grid.HasClearance(5, 5, 0.01f), "la case de l'obstacle");
            Assert.IsTrue(grid.HasClearance(5, 5, 0f));

            // En diagonale : centre (0,7 ; 0,7), coin du voxel (1 ; 1), distance 0,424 m.
            Assert.IsTrue(grid.HasClearance(3, 3, 0.42f));
            Assert.IsFalse(grid.HasClearance(3, 3, 0.43f));

            // Un voxel sous la tranche ne compte pas ; au-delà du maximum mémorisé, la demande est plafonnée.
            Assert.IsTrue(grid.HasClearance(15, 5, 0.5f));
            Assert.IsTrue(grid.HasClearance(12, 5, 5f), "à 1,3 m : plafonné à 1 m");
            Assert.IsFalse(grid.HasClearance(8, 5, 5f), "à 0,6 m");
            Assert.IsTrue(grid.HasClearance(100, 100, 1f), "hors fenêtre : rien de connu");
        }

        [Test]
        public void MeasuredFloorVoxelsAreFloorEvenWithoutPlane()
        {
            var occupancy = new OccupancyGrid();
            WorldTestKit.FillFloor(occupancy, Floor, 0f, 0f, 1f, 1f);
            WorldTestKit.FillOnFloor(occupancy, new Vector3(0.4f, 0f, 0.4f), new Vector3(0.6f, 1f, 0.6f));
            var grid = new NavigationGrid();
            grid.Build(occupancy.Snapshot, null, Floor, Vector3.Zero);
            Assert.IsTrue(grid.IsWalkable(0.1f, 0.1f));
            Assert.IsFalse(grid.IsWalkable(0.5f, 0.5f), "sous l'obstacle");
            Assert.IsFalse(grid.IsOnFloor(2, 2), "un pied de meuble n'est pas du sol mesuré");
            Assert.IsFalse(grid.IsWalkable(1.1f, 0.1f));
            Assert.AreEqual(24 * 0.04f, grid.DetectedFloorArea, 1e-4f);

            var strict = new NavigationGrid(new WorldSettings { VoxelFloorSupport = false });
            strict.Build(occupancy.Snapshot, null, Floor, Vector3.Zero);
            Assert.IsFalse(strict.IsWalkable(0.1f, 0.1f));
            Assert.AreEqual(0f, strict.DetectedFloorArea);
        }

        [Test]
        public void NothingIsFloorBeyondTheGridUnlessPlanesAreTrustedThere()
        {
            // Un trottoir de 60 m de long ; un obstacle connu à 10 m.
            var occupancy = new OccupancyGrid();
            Obstacle(occupancy, 10f, 0.4f, 1f);
            HorizontalPlane[] planes = { HorizontalPlane.FromBounds(Floor, -1f, 0f, 60f, 2f) };
            var grid = new NavigationGrid();
            grid.Build(occupancy.Snapshot, planes, Floor, new Vector3(0.1f, 0f, 1f));
            Assert.IsTrue(grid.IsWalkable(14.7f, 1f));
            Assert.IsFalse(grid.IsWalkable(15.3f, 1f), "au-delà des 15 m de la grille d'occupation");

            var far = new NavigationGrid(new WorldSettings { PlaneFloorBeyondGrid = true });
            far.Build(occupancy.Snapshot, planes, Floor, new Vector3(0.1f, 0f, 1f));
            Assert.IsTrue(far.IsWalkable(15.3f, 1f));
            Assert.IsTrue(far.IsWalkable(49.7f, 1f));
            Assert.IsFalse(far.IsWalkable(50.3f, 1f), "jamais à plus de 50 m (spec, section 7)");
            Assert.IsFalse(far.IsWalkable(10.05f, 0.45f), "un voxel connu occupe la case");
            Assert.IsFalse(far.IsWalkable(30f, 2.3f), "hors du plan");

            // Le centre suit le joueur.
            far.Build(occupancy.Snapshot, planes, Floor, new Vector3(30f, 0f, 1f));
            Assert.IsTrue(far.IsWalkable(59.7f, 1f));
            Assert.IsTrue(far.IsWalkable(-0.5f, 1f));
        }

        [Test]
        public void BuildReplacesEverythingAndRemembersItsSource()
        {
            var occupancy = new OccupancyGrid();
            Obstacle(occupancy, 0.2f, 0.2f, 1f);
            var grid = new NavigationGrid();
            Assert.AreEqual(-1, grid.SourceVersion);
            Assert.IsFalse(grid.IsWalkable(0.5f, 0.5f), "vide avant la première construction");
            HorizontalPlane[] planes = { HorizontalPlane.FromBounds(Floor, 0f, 0f, 1f, 1f) };
            grid.Build(occupancy.Snapshot, planes, Floor, Vector3.Zero);
            Assert.AreEqual(occupancy.Snapshot.Version, grid.SourceVersion);
            Assert.IsFalse(grid.IsWalkable(0.25f, 0.25f));

            WorldTestKit.Empty(occupancy, new Vector3(0.2f, Floor + 1f, 0.2f), new Vector3(0.3f, Floor + 1.1f, 0.3f));
            Assert.AreNotEqual(occupancy.Snapshot.Version, grid.SourceVersion);
            grid.Build(occupancy.Snapshot, planes, Floor, Vector3.Zero);
            Assert.IsTrue(grid.IsWalkable(0.25f, 0.25f), "l'obstacle a disparu");

            grid.Build(occupancy.Snapshot, planes, Floor, new Vector3(float.NaN, 0f, 0f));
            Assert.AreEqual(0f, grid.DetectedFloorArea, "centre non fini : grille vide");
            grid.Build(occupancy.Snapshot, planes, Floor, Vector3.Zero);
            grid.Clear(7);
            Assert.AreEqual(7, grid.SourceVersion);
            Assert.IsFalse(grid.IsWalkable(0.5f, 0.5f));
            Assert.AreEqual(0f, grid.DetectedFloorArea);
        }
    }
}
