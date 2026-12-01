using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using Game.AR.World;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Scénarios sur des pièces scannées : obstacle qui apparaît puis disparaît, zone fermée,
    /// sol validé par les plans au-delà de la grille, et mesures de durée indicatives.
    /// </summary>
    public sealed class ConformanceScenarioTests
    {
        [Test]
        public void ObstacleThatAppearsThenDisappearsReachesNavigationAndLinesOfSight()
        {
            // Pièce propre à ce test : elle est modifiée en cours de route.
            SyntheticScan scan = SyntheticScan.LivingRoom(SyntheticScan.OffLattice, ConformanceRoom.ShiftedFloor);
            scan.ScanEverywhere();
            HorizontalPlane[] planes = { scan.FloorPlane };
            ArWorldGeometry world = scan.BuildWorld();
            Vector3 player = scan.Player;
            var spot = new Vector3(1.5f, 0f, -1f) + scan.Offset;
            var behind = new Vector3(2.1f, 0.9f, -0.75f) + scan.Offset;
            float open = world.PlayableArea;
            Assert.IsTrue(world.IsWalkable(spot));
            Assert.IsTrue(world.IsLineClear(player, behind));

            // Quelqu'un pose un carton de 60 × 60 × 120 cm ; le joueur regarde autour de lui.
            int box = scan.AddBox(new Vector3(1.2f, 0f, -1.3f), new Vector3(1.8f, 1.2f, -0.7f));
            scan.Sweep(player);
            Assert.IsTrue(world.IsStale(0));
            world.Rebuild(planes);
            Assert.IsFalse(scan.Fake.IsWalkable(spot), "référence");
            Assert.IsFalse(world.IsWalkable(spot));
            Assert.IsFalse(world.IsLineClear(player, behind), "le carton cache ce qui est derrière lui");
            Assert.IsFalse(scan.Fake.IsLineClear(player, behind), "référence");
            Assert.That(open - world.PlayableArea, Is.InRange(0.3f, 1.2f), "9 à 16 cases de moins, plus l'ombre du carton");

            // Le carton est repris : les images suivantes vident ses voxels.
            Assert.IsTrue(scan.Fake.RemoveBox(box));
            scan.Sweep(player);
            world.Rebuild(planes);
            Assert.IsTrue(world.IsWalkable(spot));
            Assert.IsTrue(world.IsLineClear(player, behind));
            Assert.AreEqual(open, world.PlayableArea, 0.2f);
        }

        [Test]
        public void ClosedAreaIsWalkableButNeitherPlayableNorASpawnPlace()
        {
            // Couloir coupé en deux par une cloison pleine, scanné des deux côtés.
            SyntheticScan scan = SyntheticScan.Corridor(SyntheticScan.OffLattice, ConformanceRoom.ShiftedFloor);
            scan.AddBox(new Vector3(-0.6f, 0f, 0.4f), new Vector3(0.6f, 2.5f, 0.6f));
            scan.ScanEverywhere();
            ArWorldGeometry world = scan.BuildWorld();
            var beyond = new Vector3(0.1f, 0f, 2.1f) + scan.Offset;
            Assert.IsTrue(world.IsWalkable(beyond));
            Assert.IsTrue(scan.Fake.IsWalkable(beyond), "référence");
            float expected = scan.Fake.PlayableArea;
            Assert.That(expected, Is.InRange(3f, 4.5f), "la moitié du couloir, côté joueur");
            Assert.That(world.PlayableArea / expected, Is.InRange(0.9f, 1.1f));

            var points = new List<Vector3>();
            Assert.Greater(world.FindSpawnPoints(new SpawnQuery(scan.Player, 0f, 12f, 0f, false, 10000), points), 0);
            Assert.IsTrue(points.TrueForAll(p => p.Z < 0.4f + scan.Offset.Z), "aucun point derrière la cloison");

            // Le joueur passe de l'autre côté : la zone change, sans reconstruction.
            world.SetPlayer(scan.ToSession(new Vector3(0.1f, 1.6f, 2.1f) + scan.Offset));
            points.Clear();
            world.FindSpawnPoints(new SpawnQuery(beyond, 0f, 12f, 0f, false, 10000), points);
            Assert.IsTrue(points.Count > 0 && points.TrueForAll(p => p.Z > 0.6f + scan.Offset.Z));
        }

        [Test]
        public void PlanesValidateFloorBeyondTheGridOnlyWhenTheSettingAllowsIt()
        {
            // La rue scannée, prolongée par un plan de trottoir jusqu'à 70 m : ARKit et ARCore
            // étendent les plans bien au-delà de la portée de la profondeur.
            ConformanceRoom room = ConformanceRoom.Get(ConformanceRoom.Street, true);
            SyntheticScan scan = room.Scan;
            HorizontalPlane[] planes = { HorizontalPlane.FromBounds(scan.FloorHeight, scan.MinX, scan.MinZ, scan.MaxX, 70f) };
            var query = new SpawnQuery(scan.Player, 15f, 50f, 0f, false, 100000);
            var points = new List<Vector3>();

            var limited = new ArWorldGeometry(scan.Grid.Snapshot);
            limited.SetPlayer(scan.PlayerInSession);
            limited.Rebuild(planes);
            Assert.AreEqual(0, limited.FindSpawnPoints(in query, points), "réglage par défaut : rien au-delà de 15 m");

            var extended = new ArWorldGeometry(scan.Grid.Snapshot, new WorldSettings { PlaneFloorBeyondGrid = true });
            extended.SetPlayer(scan.PlayerInSession);
            extended.Rebuild(planes);
            Assert.Greater(extended.FindSpawnPoints(in query, points), 5000);
            float farthest = 0f;
            foreach (Vector3 point in points)
            {
                Assert.IsTrue(planes[0].Contains(point.X, point.Z), "sur le sol détecté");
                Assert.IsTrue(extended.IsWalkable(point));
                farthest = MathF.Max(farthest, Vector3.Distance(point, new Vector3(scan.Player.X, 0f, scan.Player.Z)));
            }

            Assert.That(farthest, Is.InRange(49.5f, 50f), "jamais à plus de 50 m");

            // À portée de la grille, rien ne change : les voitures restent des obstacles.
            Assert.AreEqual(limited.IsWalkable(new Vector3(2.9f, 0f, 0f) + scan.Offset), extended.IsWalkable(new Vector3(2.9f, 0f, 0f) + scan.Offset));
            Assert.IsFalse(extended.IsWalkable(new Vector3(2.1f, 0f, 0f) + scan.Offset));
            Assert.Greater(extended.PlayableArea, limited.PlayableArea + 200f);
        }

        [Test]
        public void IndicativeTimingsOnTheStreet()
        {
            // Durées indicatives, affichées et non vérifiées : elles dépendent de la machine.
            ConformanceRoom room = ConformanceRoom.Get(ConformanceRoom.Street, true);
            ArWorldGeometry world = room.World;
            Vector3 player = room.Scan.Player;
            HorizontalPlane[] planes = { room.Scan.FloorPlane };
            var points = new List<Vector3>(256);
            var query = new SpawnQuery(player, 3f, 12f, 0.5f, true, 256);
            world.Rebuild(planes);
            world.FindSpawnPoints(in query, points);

            // Huit tours, le meilleur de chaque mesure : les premiers laissent le code se
            // compiler puis s'optimiser (.NET n'optimise une méthode qu'après un délai).
            double rebuild = double.MaxValue;
            double spawn = double.MaxValue;
            double walk = double.MaxValue;
            double lines = double.MaxValue;
            int walkable = 0;
            int clear = 0;
            for (int pass = 0; pass < 8; pass++)
            {
                Thread.Sleep(pass < 3 ? 150 : 0);
                var watch = Stopwatch.StartNew();
                for (int n = 0; n < 10; n++)
                {
                    world.Rebuild(planes);
                }

                rebuild = Math.Min(rebuild, watch.Elapsed.TotalMilliseconds / 10);
                watch.Restart();
                for (int n = 0; n < 10; n++)
                {
                    points.Clear();
                    world.FindSpawnPoints(in query, points);
                }

                spawn = Math.Min(spawn, watch.Elapsed.TotalMilliseconds / 10);
                uint seed = 5u;
                walkable = 0;
                clear = 0;
                watch.Restart();
                for (int n = 0; n < 10000; n++)
                {
                    walkable += world.IsWalkable(room.RandomPoint(ref seed, 0f, 0f)) ? 1 : 0;
                }

                walk = Math.Min(walk, watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                for (int n = 0; n < 1000; n++)
                {
                    clear += world.IsLineClear(room.RandomPoint(ref seed, 0.3f, 1.9f), room.RandomPoint(ref seed, 0.3f, 1.9f)) ? 1 : 0;
                }

                lines = Math.Min(lines, watch.Elapsed.TotalMilliseconds);
            }

            Console.WriteLine($"rue : reconstruction {rebuild:F2} ms, FindSpawnPoints (256 points à 12 m) {spawn:F2} ms, 10 000 IsWalkable {walk:F3} ms, 1 000 IsLineClear {lines:F2} ms");
            Assert.AreEqual(256, points.Count);
            Assert.That(walkable, Is.InRange(7000, 9500));
            Assert.That(clear, Is.InRange(600, 1000));
        }
    }
}
