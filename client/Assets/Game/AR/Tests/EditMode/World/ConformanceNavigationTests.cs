using System;
using System.Numerics;
using Game.AR.World;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Conformité croisée, sol et navigation : les trois pièces de <c>Game.Core</c> sont
    /// scannées par des images de profondeur synthétiques, puis <see cref="ArWorldGeometry"/>
    /// est comparé à <see cref="FakeWorldGeometry"/>. Les seuils sont fixés un peu sous les
    /// valeurs mesurées, rappelées à côté de chaque cas. Les écarts ont trois causes :
    /// une face posée sur une limite de voxel remplit aussi le voxel d'à côté (pose alignée :
    /// la case voisine d'un obstacle est bloquée) ; un obstacle qui mord de moins d'un voxel
    /// sur une case peut être vidé par les rayons qui le frôlent (limite de l'annexe E relevée
    /// au lot de la grille) ; l'intérieur d'un obstacle plus haut que le regard n'est jamais vu.
    /// </summary>
    public sealed class ConformanceNavigationTests
    {
        const float Cell = 0.2f;

        [Test]
        public void RebuiltRoomsAreTheRoomsOfGameCore()
        {
            Compare(SyntheticScan.LivingRoom().Fake, FakeWorldGeometry.LivingRoom(), 3f);
            Compare(SyntheticScan.Street().Fake, FakeWorldGeometry.Street(), 13f);
            Compare(SyntheticScan.Corridor().Fake, FakeWorldGeometry.Corridor(), 5f);
        }

        static void Compare(FakeWorldGeometry rebuilt, FakeWorldGeometry original, float reach)
        {
            Assert.AreEqual(original.PlayerPosition, rebuilt.PlayerPosition);
            Assert.AreEqual(original.PlayableArea, rebuilt.PlayableArea);
            Assert.AreEqual(original.DetectedFloorArea, rebuilt.DetectedFloorArea);
            uint seed = 7u;
            for (float z = -reach; z < reach; z += 0.1f)
            {
                for (float x = -5f; x < 5f; x += 0.1f)
                {
                    var point = new Vector3(x, 2.6f * ConformanceRoom.Next(ref seed), z);
                    Assert.AreEqual(original.IsWalkable(point), rebuilt.IsWalkable(point));
                    Assert.AreEqual(original.IsOccupied(point), rebuilt.IsOccupied(point));
                }
            }
        }

        // Mesuré, accord et cases praticables à tort : salon 88,9 % (5) et 97,9 % (18), couloir
        // 94,5 % (0) et 98,0 % (9), rue 98,3 % (0) et 98,9 % (59). Les cases praticables à tort
        // sont l'intérieur de la bibliothèque et des voitures, jamais vu, et, en pose décalée,
        // des cases où un mur ou un meuble ne mord que de 3 cm.
        [TestCase(ConformanceRoom.Living, false, 0.87, 8)]
        [TestCase(ConformanceRoom.Living, true, 0.96, 25)]
        [TestCase(ConformanceRoom.Corridor, false, 0.93, 0)]
        [TestCase(ConformanceRoom.Corridor, true, 0.96, 14)]
        [TestCase(ConformanceRoom.Street, false, 0.97, 0)]
        [TestCase(ConformanceRoom.Street, true, 0.975, 80)]
        public void WalkableCellsAgreeUpToTheCellsThatTouchAnObstacle(string name, bool shifted, double minAgreement, int maxGained)
        {
            ConformanceRoom room = ConformanceRoom.Get(name, shifted);
            int total = 0;
            int agree = 0;
            int lostAwayFromObstacles = 0;
            int gained = 0;
            for (float z = room.Scan.MinZ - 0.3f; z < room.Scan.MaxZ + 0.4f; z += Cell)
            {
                for (float x = room.Scan.MinX - 0.3f; x < room.Scan.MaxX + 0.4f; x += Cell)
                {
                    var point = new Vector3(x, 0f, z);
                    bool expected = room.Fake.IsWalkable(point);
                    bool actual = room.World.IsWalkable(point);
                    total++;
                    agree += expected == actual ? 1 : 0;
                    gained += actual && !expected ? 1 : 0;
                    lostAwayFromObstacles += expected && !actual && !room.TouchesAnObstacle(point) ? 1 : 0;
                }
            }

            double agreement = (double)agree / total;
            Console.WriteLine($"{name} décalé={shifted} : accord {agreement:P1} sur {total} cases, {gained} praticables à tort");
            Assert.GreaterOrEqual(agreement, minAgreement);

            // Une case praticable n'est perdue qu'au contact d'un obstacle ou du bord du sol.
            Assert.AreEqual(0, lostAwayFromObstacles);

            Assert.LessOrEqual(gained, maxGained);
        }

        // Mesuré, surface AR / surface de référence : salon 0,846 et 1,039, couloir 0,900 et
        // 1,046, rue 0,977 et 1,006. Pose décalée : à 5 % près. Pose alignée : jamais plus que
        // la référence, et au pire la couronne de cases au contact des obstacles en moins.
        [TestCase(ConformanceRoom.Living, false)]
        [TestCase(ConformanceRoom.Living, true)]
        [TestCase(ConformanceRoom.Corridor, false)]
        [TestCase(ConformanceRoom.Corridor, true)]
        [TestCase(ConformanceRoom.Street, false)]
        [TestCase(ConformanceRoom.Street, true)]
        public void PlayableAreaAgrees(string name, bool shifted)
        {
            ConformanceRoom room = ConformanceRoom.Get(name, shifted);
            float expected = room.Fake.PlayableArea;
            float actual = room.World.PlayableArea;
            Console.WriteLine($"{name} décalé={shifted} : surface jouable {actual:F2} m², référence {expected:F2} m²");
            if (shifted)
            {
                Assert.That(actual / expected, Is.InRange(0.95f, 1.05f));
                return;
            }

            float ring = 0f;
            for (float z = room.Scan.MinZ + 0.1f; z < room.Scan.MaxZ; z += Cell)
            {
                for (float x = room.Scan.MinX + 0.1f; x < room.Scan.MaxX; x += Cell)
                {
                    var point = new Vector3(x, 0f, z);
                    ring += room.Fake.IsWalkable(point) && room.TouchesAnObstacle(point) ? Cell * Cell : 0f;
                }
            }

            Assert.LessOrEqual(actual, expected + 1e-3f);
            Assert.GreaterOrEqual(actual, expected - ring);
            Assert.GreaterOrEqual(actual / expected, 0.8f);
        }

        [TestCase(ConformanceRoom.Living)]
        [TestCase(ConformanceRoom.Corridor)]
        [TestCase(ConformanceRoom.Street)]
        public void DetectedFloorIsTheFloorOfTheRoom(string name)
        {
            // Pose alignée : le sol couvre des cases entières, les aires sont égales.
            ConformanceRoom aligned = ConformanceRoom.Get(name, false);
            Assert.AreEqual(aligned.Fake.DetectedFloorArea, aligned.World.DetectedFloorArea, 0.05f);

            // Pose décalée : seules les cases entièrement sur le sol comptent, donc un peu
            // moins, au pire une rangée de cases sur chaque bord.
            ConformanceRoom shifted = ConformanceRoom.Get(name, true);
            SyntheticScan scan = shifted.Scan;
            float border = 2f * Cell * ((scan.MaxX - scan.MinX) + (scan.MaxZ - scan.MinZ));
            Assert.That(shifted.World.DetectedFloorArea, Is.InRange(shifted.Fake.DetectedFloorArea - border, shifted.Fake.DetectedFloorArea + 0.05f));
        }

        [TestCase(ConformanceRoom.Living)]
        [TestCase(ConformanceRoom.Corridor)]
        [TestCase(ConformanceRoom.Street)]
        public void SessionWithItsFloorBelowTheOriginStillHasTheGameFloorAtHeightZero(string name)
        {
            ConformanceRoom room = ConformanceRoom.Get(name, true);
            ArWorldGeometry world = room.World;
            Assert.AreEqual(ConformanceRoom.ShiftedFloor, world.Frame.FloorHeight, 1e-5f);
            Vector3 player = room.Scan.Player;
            Assert.AreEqual(player.Y, world.Frame.ToGame(room.Scan.PlayerInSession).Y, 1e-5f);

            // Le sol est à y = 0 : un rayon vers le bas le touche à la hauteur de la caméra.
            Assert.IsTrue(world.Raycast(player, -Vector3.UnitY, 5f, out GeometryHit hit));
            Assert.AreEqual(player.Y, hit.Distance, 1e-4f);
            Assert.AreEqual(0f, hit.Point.Y);
            Assert.IsTrue(world.IsWalkable(new Vector3(player.X, 0f, player.Z)));
            Assert.IsFalse(world.IsOccupied(new Vector3(player.X, 1f, player.Z)));

            // Sans aucun plan, le sol vient des voxels : même repère à un demi-voxel près. Seules
            // les cases où le sol a été mesuré comptent : dans la rue, les rayons rasants en
            // laissent 11 % de côté (mesuré : salon 1,03, couloir 1,05, rue 0,89).
            ArWorldGeometry fromVoxels = room.Scan.BuildWorld(null, false);
            Assert.AreEqual(ConformanceRoom.ShiftedFloor, fromVoxels.Frame.FloorHeight, 0.05f);
            Console.WriteLine($"{name} sans plan : sol {fromVoxels.Frame.FloorHeight:F3}, surface {fromVoxels.PlayableArea:F2} m², référence {room.Fake.PlayableArea:F2} m²");
            Assert.That(fromVoxels.PlayableArea / room.Fake.PlayableArea, Is.InRange(0.85f, 1.1f));
        }
    }
}
