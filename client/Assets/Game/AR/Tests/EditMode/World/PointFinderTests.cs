using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Points d'apparition et de couverture sur une scène posée à la main : sol de
    /// 6 × 6 m, mur de 2 m de haut le long de x = 3, de z = 1 à z = 5.</summary>
    public sealed class PointFinderTests
    {
        const float Floor = WorldTestKit.Floor;

        static readonly Vector3 Player = new Vector3(1.5f, 1.6f, 3f);

        OccupancyGrid _occupancy;
        NavigationGrid _grid;
        PlayableZone _zone;
        PointFinder _finder;
        List<Vector3> _results;

        [SetUp]
        public void BuildFloorWithAWall()
        {
            _occupancy = new OccupancyGrid();
            WorldTestKit.FillOnFloor(_occupancy, new Vector3(3f, 0f, 1f), new Vector3(3.2f, 2f, 5f));
            _grid = WorldTestKit.Navigation(_occupancy, 0f, 0f, 6f, 6f);
            _zone = new PlayableZone();
            _zone.Fill(_grid, Player.X, Player.Z, 0f);
            _finder = new PointFinder();
            _results = new List<Vector3>();
        }

        int Spawn(float min, float max, float clearance, bool outOfSight, int maxResults = 10000)
        {
            _results.Clear();
            var query = new SpawnQuery(Player, min, max, clearance, outOfSight, maxResults);
            return _finder.FindSpawnPoints(_grid, _zone, _occupancy.Snapshot, in query, 1f, _results);
        }

        static float Distance(Vector3 a, Vector3 b)
        {
            return MathF.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
        }

        bool InSight(Vector3 point)
        {
            Vector3 lift = new Vector3(0f, Floor, 0f);
            return _occupancy.Snapshot.IsLineClear(Player + lift, new Vector3(point.X, 1f, point.Z) + lift);
        }

        [Test]
        public void SpawnPointsAreCellCentresWithinTheDistancesNearestFirst()
        {
            int count = Spawn(1f, 2.5f, 0f, false);
            Assert.AreEqual(_results.Count, count);
            Assert.Greater(count, 300);
            for (int n = 0; n < count; n++)
            {
                Vector3 point = _results[n];
                float distance = Distance(point, Player);
                Assert.That(distance, Is.InRange(1f, 2.5f));
                Assert.AreEqual(0f, point.Y);
                Assert.AreEqual(0.1f, point.X - (MathF.Floor(point.X / 0.2f) * 0.2f), 1e-4f, "centre de case");
                Assert.IsTrue(_grid.IsWalkable(point.X, point.Z));
                if (n > 0)
                {
                    Assert.GreaterOrEqual(distance, Distance(_results[n - 1], Player));
                }
            }

            // Les plus proches : une case sur le côté, à 1 m en X et 0,1 m en Z.
            Assert.AreEqual(1.005f, Distance(_results[0], Player), 1e-3f);
            Assert.AreEqual(2.48f, Distance(_results[count - 1], Player), 0.03f);

            Assert.AreEqual(5, Spawn(1f, 2.5f, 0f, false, 5));
            Assert.AreEqual(5, _results.Count);
            Assert.AreEqual(0, Spawn(1f, 2.5f, 0f, false, 0));
            Assert.AreEqual(0, Spawn(8f, 9f, 0f, false), "plus loin que le sol");
            Assert.AreEqual(0, Spawn(3f, 2f, 0f, false), "distances inversées");
        }

        [Test]
        public void SpawnPointsKeepTheirClearanceFromObstacles()
        {
            Spawn(0f, 10f, 0f, false);
            Assert.IsTrue(_results.Exists(p => MathF.Abs(p.X - 2.9f) < 0.01f && MathF.Abs(p.Z - 3.1f) < 0.01f), "contre le mur");
            int free = _results.Count;

            // Avec 0,5 m : à 0,3 m du mur c'est non, à 0,5 m c'est oui.
            Spawn(0f, 10f, 0.5f, false);
            Assert.Less(_results.Count, free);
            Assert.IsFalse(_results.Exists(p => p.X > 2.6f && p.X < 3.6f && p.Z > 1f && p.Z < 5f));
            Assert.IsTrue(_results.Exists(p => MathF.Abs(p.X - 2.5f) < 0.01f && MathF.Abs(p.Z - 3.1f) < 0.01f));
            Assert.IsTrue(_results.Exists(p => MathF.Abs(p.X - 3.7f) < 0.01f && MathF.Abs(p.Z - 3.1f) < 0.01f));
            Assert.IsTrue(_results.Exists(p => MathF.Abs(p.X - 3.1f) < 0.01f && MathF.Abs(p.Z - 0.5f) < 0.01f), "au bout du mur");
        }

        [Test]
        public void HiddenSpawnPointsComeFirstWhenAsked()
        {
            int count = Spawn(1f, 4f, 0.5f, true);
            int hidden = 0;
            while (hidden < count && !InSight(_results[hidden]))
            {
                hidden++;
            }

            Assert.Greater(hidden, 20, "des points derrière le mur");
            Assert.Greater(count - hidden, 100);
            Assert.Greater(_results[0].X, 3.2f);
            for (int n = 1; n < count; n++)
            {
                Assert.IsTrue(n < hidden || InSight(_results[n]), "un point caché après un point en vue");
                if (n != hidden)
                {
                    Assert.GreaterOrEqual(Distance(_results[n], Player), Distance(_results[n - 1], Player), "rang " + n);
                }
            }

            // Limité à moins que le nombre de points cachés : seulement eux, les plus proches.
            var all = new List<Vector3>(_results);
            Assert.AreEqual(10, Spawn(1f, 4f, 0.5f, true, 10));
            CollectionAssert.AreEqual(all.GetRange(0, 10), _results);

            // Même ensemble de points sans la préférence, dans un autre ordre.
            Assert.AreEqual(count, Spawn(1f, 4f, 0.5f, false));
            CollectionAssert.AreEquivalent(all, _results);
            Assert.Less(_results[0].X, 3f);
        }

        [Test]
        public void SpawnPointsStayInThePlayerZone()
        {
            // Le mur est prolongé jusqu'aux bords du sol : l'autre côté n'est plus relié.
            WorldTestKit.FillOnFloor(_occupancy, new Vector3(3f, 0f, 0f), new Vector3(3.2f, 2f, 6f));
            _grid = WorldTestKit.Navigation(_occupancy, 0f, 0f, 6f, 6f);
            _zone.Fill(_grid, Player.X, Player.Z, 0f);
            Assert.IsTrue(_grid.IsWalkable(4.5f, 3f));
            Assert.Greater(Spawn(0f, 10f, 0f, true), 0);
            Assert.IsFalse(_results.Exists(p => p.X > 3f));

            _zone.Fill(_grid, 20f, 20f, 0f);
            Assert.AreEqual(0, Spawn(0f, 10f, 0f, false), "joueur hors du sol : aucune zone");
            Assert.AreEqual(0, _finder.FindSpawnPoints(new NavigationGrid(), _zone, _occupancy.Snapshot, new SpawnQuery(Player, 0f, 10f, 0f, false, 10), 1f, _results));
            var nowhere = new SpawnQuery(new Vector3(float.NaN, 0f, 0f), 0f, 10f, 0f, false, 10);
            Assert.AreEqual(0, _finder.FindSpawnPoints(_grid, _zone, _occupancy.Snapshot, in nowhere, 1f, _results));
        }

        [Test]
        public void CoverPointsAreNextToAnObstacleAndHiddenFromTheThreat()
        {
            // Un robot de l'autre côté du mur cherche à se cacher du joueur.
            var robot = new Vector3(4.5f, 0f, 3f);
            var query = new CoverQuery(robot, 2f, Player, 1f, 1000);
            int count = _finder.FindCoverPoints(_grid, _zone, _occupancy.Snapshot, in query, _results);
            Assert.AreEqual(_results.Count, count);
            Assert.Greater(count, 10);
            Vector3 lift = new Vector3(0f, Floor, 0f);
            for (int n = 0; n < count; n++)
            {
                Vector3 point = _results[n];
                Assert.AreEqual(3.3f, point.X, 1e-4f, "la colonne de cases qui longe le mur, côté robot");
                Assert.LessOrEqual(Distance(point, robot), 2f);
                Assert.IsFalse(_occupancy.Snapshot.IsLineClear(new Vector3(point.X, 1f, point.Z) + lift, Player + lift));
                Assert.IsTrue(n == 0 || Distance(point, robot) >= Distance(_results[n - 1], robot));
            }

            Assert.AreEqual(2.9f, _results[0].Z, 1e-4f, "le plus proche ; à égalité, Z le plus petit");
            Assert.AreEqual(3.1f, _results[1].Z, 1e-4f);

            _results.Clear();
            Assert.AreEqual(3, _finder.FindCoverPoints(_grid, _zone, _occupancy.Snapshot, new CoverQuery(robot, 2f, Player, 1f, 3), _results));
            _results.Clear();
            Assert.AreEqual(0, _finder.FindCoverPoints(_grid, _zone, _occupancy.Snapshot, new CoverQuery(robot, 1f, Player, 1f, 9), _results), "mur hors du rayon");

            // Sonde plus haute que le mur : la ligne passe au-dessus, plus de couverture.
            Assert.AreEqual(0, _finder.FindCoverPoints(_grid, _zone, _occupancy.Snapshot, new CoverQuery(robot, 2f, Player, 2.6f, 9), _results));

            // Menace du même côté que le robot : le mur ne cache plus rien de ce côté-là.
            var behind = new CoverQuery(robot, 2f, new Vector3(5.5f, 1.6f, 3f), 1f, 1000);
            Assert.Greater(_finder.FindCoverPoints(_grid, _zone, _occupancy.Snapshot, in behind, _results), 0);
            Assert.IsTrue(_results.TrueForAll(p => p.X < 3f), "seulement de l'autre côté du mur");
        }
    }
}
