using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Game.AR.TierD;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Spawning;
using NUnit.Framework;

namespace Game.AR.Tests.TierD
{
    /// <summary>Géométrie plate du niveau D (ADR 0016, point 5). Sans Unity.</summary>
    public sealed class FlatWorldGeometryTests
    {
        static readonly Vector3 Eye = new Vector3(0f, 1.4f, 0f);

        static FlatWorldGeometry World() => new FlatWorldGeometry(OrientationPoseTests.Settings(), 0.2f);

        static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

        [Test]
        public void AreasComeFromTheSettingsAndThereIsNoCover()
        {
            FlatWorldGeometry world = World();
            Assert.AreEqual(60f, world.PlayableArea);
            Assert.AreEqual(60f, world.DetectedFloorArea, "le scan se termine tout de suite");
            Assert.AreEqual(0.2f, world.NavCellSize);
            var cover = new List<Vector3>();
            Assert.AreEqual(0, world.FindCoverPoints(new CoverQuery(new Vector3(0f, 0f, 6f), 5f, Eye, 0.5f, 16), cover));
            Assert.IsEmpty(cover);
        }

        [Test]
        public void RaysHitTheFloorOnly()
        {
            FlatWorldGeometry world = World();
            Vector3 down = Vector3.Normalize(new Vector3(0f, -1.4f, 5f));
            Assert.IsTrue(world.Raycast(Eye, down, 30f, out GeometryHit hit));
            Assert.AreEqual(0f, hit.Point.Y);
            Assert.AreEqual(5f, hit.Point.Z, 1e-4f);
            Assert.AreEqual(Vector3.Distance(Eye, new Vector3(0f, 0f, 5f)), hit.Distance, 1e-4f);
            Assert.IsFalse(world.Raycast(Eye, down, 5f, out _), "sol hors de portée");
            Assert.IsFalse(world.Raycast(Eye, Vector3.UnitZ, 100f, out _), "à l'horizontale, rien");
            Assert.IsFalse(world.Raycast(Eye, Vector3.Normalize(new Vector3(0f, 1f, 1f)), 100f, out _), "vers le haut, rien");
            Assert.IsTrue(world.Raycast(new Vector3(0f, -0.5f, 0f), Vector3.UnitY, 1f, out GeometryHit inside));
            Assert.AreEqual(0f, inside.Distance, "parti de sous le sol");
        }

        [Test]
        public void LinesAboveTheFloorAreAlwaysClear()
        {
            FlatWorldGeometry world = World();
            Assert.IsTrue(world.IsLineClear(Eye, new Vector3(0f, 0f, 6f)), "pieds d'un robot au sol");
            Assert.IsTrue(world.IsLineClear(Eye, new Vector3(-10f, 2f, -10f)), "derrière le joueur, rien ne couvre");
            Assert.IsTrue(world.IsLineClear(Eye, new Vector3(0f, -0.005f, 6f)), "arrondi au sol");
            Assert.IsFalse(world.IsLineClear(Eye, new Vector3(0f, -0.5f, 6f)), "sous le sol");
            Assert.IsFalse(world.IsOccupied(new Vector3(3f, 0f, 3f)));
            Assert.IsTrue(world.IsOccupied(new Vector3(3f, -0.2f, 3f)));
            Assert.IsTrue(world.IsWalkable(new Vector3(0f, 0f, 14.9f)));
            Assert.IsFalse(world.IsWalkable(new Vector3(0f, 0f, 15.1f)), "au-delà de l'arène");
        }

        [Test]
        public void SpawnPointsLieOnTheRingCutAtTheArenaAndSpreadAround()
        {
            FlatWorldGeometry world = World();
            var points = new List<Vector3>();
            Assert.AreEqual(64, world.FindSpawnPoints(new SpawnQuery(Eye, 4f, 15f, 0.5f, true, 64), points));
            var quadrants = new HashSet<int>();
            foreach (Vector3 p in points)
            {
                Assert.AreEqual(0f, p.Y, "au sol");
                Assert.That(Horizontal(p, Eye), Is.InRange(4f - 1e-3f, 15f + 1e-3f));
                quadrants.Add((p.X >= 0f ? 1 : 0) + (p.Z >= 0f ? 2 : 0));
            }

            Assert.AreEqual(4, quadrants.Count, "tout autour du joueur");
            Assert.Greater(Horizontal(points[0], points[1]), 2f, "deux premiers points espacés");

            var objects = new List<Vector3>();
            world.FindSpawnPoints(new SpawnQuery(Eye, 3f, 8f, 0f, false, 32), objects);
            Assert.That(objects.ConvertAll(p => Horizontal(p, Eye)), Is.All.InRange(3f - 1e-3f, 8f + 1e-3f), "objets à 3–8 m (point 7)");
            Assert.AreNotEqual(points[0], objects[0], "l'angle de départ tourne d'un appel à l'autre");

            var far = new List<Vector3>();
            world.FindSpawnPoints(new SpawnQuery(Eye, 10f, 30f, 0f, false, 32), far);
            Assert.That(far.ConvertAll(p => Horizontal(p, Eye)), Is.All.LessThanOrEqualTo(15f), "coupé à l'arène");
            Assert.AreEqual(0, world.FindSpawnPoints(new SpawnQuery(Eye, 9f, 8f, 0f, false, 8), far), "anneau vide");
        }

        [Test]
        public void CorePlacesTheRobotsBetweenFourMetersAndTheArena()
        {
            BalanceConfig balance = BalanceLoader.LoadFromDirectory(BalanceDirectory());
            for (ulong seed = 0; seed < 10; seed++)
            {
                var robots = new List<EncounterRobot>();
                for (uint id = 1; id <= 6; id++)
                {
                    robots.Add(new EncounterRobot { RobotId = id, Type = (RobotType)(id % 4) });
                }

                var placed = new List<RobotPlacement>();
                var unplaced = new List<EncounterRobot>();
                SpawnPlacer.Place(balance, robots, new[] { Eye }, World(), new SeededRandom(seed), placed, unplaced);
                Assert.IsEmpty(unplaced, $"graine {seed}");
                foreach (RobotPlacement robot in placed)
                {
                    Assert.That(Horizontal(robot.Position, Eye), Is.InRange(4f, 15f), $"graine {seed}");
                }
            }
        }

        /// <summary>Dossier <c>balance/</c> du dépôt, retrouvé en remontant depuis ce fichier source.</summary>
        static string BalanceDirectory([CallerFilePath] string sourceFile = "")
        {
            for (string directory = Path.GetDirectoryName(sourceFile); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
            {
                string candidate = Path.Combine(directory, "balance");
                if (File.Exists(Path.Combine(candidate, BalanceLoader.WeaponsFile)))
                {
                    return candidate;
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable au-dessus de " + sourceFile);
        }
    }
}
