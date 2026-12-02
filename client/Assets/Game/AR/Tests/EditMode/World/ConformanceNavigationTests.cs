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
    /// valeurs mesurées, rappelées à côté de chaque cas. Il reste une cause d'écart :
    /// l'intérieur et l'arrière d'un obstacle plus haut que le regard ne sont jamais vus. Les
    /// deux autres ont disparu avec la règle d'intégration par défaut
    /// (<c>IntegrationRule.SurfaceAware</c>) : une face posée sur une limite de voxel ne remplit
    /// plus le voxel libre d'à côté, et un obstacle qui mord de moins d'un voxel n'est plus
    /// vidé par les rayons qui le frôlent.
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

        // Mesuré, accord et cases praticables à tort, depuis qu'un voxel qui mord sur la tranche
        // de navigation bloque sa case (ADR 0004 amendée) : salon 99,9 % (0) et 99,3 % (6),
        // couloir 100 % (0) et 100 % (0), rue 99,8 % (0) et 100 % (0) ; avec la règle du centre
        // du voxel : salon 99,3 % (5) et 98,8 % (10). À la lettre (annexe E, étapes 5 et 6) :
        // 88,9 % (5) et 97,9 % (18), 94,5 % (0) et 98,0 % (9), 98,3 % (0) et 98,9 % (59). Les
        // cases praticables à tort qui restent sont la moitié arrière de la bibliothèque,
        // jamais vue. Seuils resserrés d'après la mesure (salon : 0,98 et 6 / 12 avant).
        [TestCase(ConformanceRoom.Living, false, 0.99, 0)]
        [TestCase(ConformanceRoom.Living, true, 0.99, 6)]
        [TestCase(ConformanceRoom.Corridor, false, 0.99, 0)]
        [TestCase(ConformanceRoom.Corridor, true, 0.99, 0)]
        [TestCase(ConformanceRoom.Street, false, 0.99, 0)]
        [TestCase(ConformanceRoom.Street, true, 0.99, 0)]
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

        // Mesuré, surface AR / surface de référence : salon 0,998 et 1,013, couloir 1,000 et
        // 1,000, rue 0,992 et 1,000 (règle du centre du voxel : salon 1,007 et 1,021, rue 0,997 ;
        // à la lettre : 0,846 et 1,039, 0,900 et 1,046, 0,977 et
        // 1,006). À 3 % près dans les deux poses. Pose alignée : jamais plus que la référence
        // augmentée des cases praticables à tort (la moitié arrière de la bibliothèque, jamais
        // vue, que le coin derrière elle relie à la zone du joueur), et au pire la couronne de
        // cases au contact des obstacles en moins.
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
            Assert.That(actual / expected, Is.InRange(0.97f, 1.03f));
            if (shifted)
            {
                return;
            }

            float ring = 0f;
            float gained = 0f;
            for (float z = room.Scan.MinZ + 0.1f; z < room.Scan.MaxZ; z += Cell)
            {
                for (float x = room.Scan.MinX + 0.1f; x < room.Scan.MaxX; x += Cell)
                {
                    var point = new Vector3(x, 0f, z);
                    ring += room.Fake.IsWalkable(point) && room.TouchesAnObstacle(point) ? Cell * Cell : 0f;
                    gained += room.World.IsWalkable(point) && !room.Fake.IsWalkable(point) ? Cell * Cell : 0f;
                }
            }

            Assert.LessOrEqual(actual, expected + gained + 1e-3f);
            Assert.GreaterOrEqual(actual, expected - ring);
        }

        // Objet posé au sol, de 13 à 30 cm, scanné depuis trois points, sur dix phases (hauteur
        // du sol et position de l'objet décalées par rapport aux voxels). Mesuré : aucun objet
        // de plus de 20 cm laissé praticable (19 sur 100 de 21 à 26 cm quand seul le centre du
        // voxel comptait) ; 37 objets de 13 à 20 cm sur 80 bloquent leur case à tort (6 avant).
        [Test]
        public void ScannedObjectTallerThanTwentyCentimetresAlwaysBlocksItsCell()
        {
            int freeWrongly = 0;
            int blockedWrongly = 0;
            for (int centimetres = 13; centimetres <= 30; centimetres++)
            {
                for (int phase = 0; phase < 10; phase++)
                {
                    SyntheticScan scan = SyntheticScan.Floor(-2f, -1f, 2f, 4f, -1.3f - (0.01f * phase));
                    float offset = 0.017f * phase;
                    var min = new Vector3(-0.15f + offset, 0f, 1.5f + offset);
                    var max = new Vector3(0.15f + offset, centimetres / 100f, 1.8f + offset);
                    scan.AddBox(min, max);
                    scan.Fake.PlayerPosition = new Vector3(0f, 1.6f, 0f);
                    scan.Sweep(new Vector3(0f, 1.5f, 0f));
                    scan.Sweep(new Vector3(-1f, 1.5f, 3f));
                    scan.Sweep(new Vector3(1.2f, 1.5f, 1.6f));
                    ArWorldGeometry world = scan.BuildWorld();
                    var center = new Vector3((min.X + max.X) / 2f, 0f, (min.Z + max.Z) / 2f);
                    bool expected = scan.Fake.IsWalkable(center);
                    bool actual = world.IsWalkable(center);
                    Assert.AreEqual(centimetres <= 20, expected, "référence");
                    freeWrongly += actual && !expected ? 1 : 0;
                    blockedWrongly += expected && !actual ? 1 : 0;
                }
            }

            Console.WriteLine($"objets de 21 à 30 cm laissés praticables : {freeWrongly} sur 100 ; objets de 13 à 20 cm bloqués à tort : {blockedWrongly} sur 80");
            Assert.AreEqual(0, freeWrongly, "un robot traverserait un objet de plus de 20 cm");
            Assert.LessOrEqual(blockedWrongly, 37);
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
