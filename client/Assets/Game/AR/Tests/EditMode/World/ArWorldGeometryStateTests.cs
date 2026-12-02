using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary><see cref="ArWorldGeometry"/> : zone du joueur, absence de sol, hystérésis, allocations. Même scène que <see cref="ArWorldGeometryTests"/>.</summary>
    public sealed class ArWorldGeometryStateTests
    {
        const float Floor = WorldTestKit.Floor;

        static readonly HorizontalPlane[] Planes = { HorizontalPlane.FromBounds(Floor, 0f, 0f, 6f, 6f) };
        static readonly Vector3 PlayerInSession = new Vector3(1.5f, 0.3f, 3f);
        static readonly Vector3 Eye = new Vector3(1.55f, 1.55f, 3.05f);

        OccupancyGrid _occupancy;
        ArWorldGeometry _world;

        [SetUp]
        public void BuildFloorWithAWall()
        {
            _occupancy = new OccupancyGrid();
            WorldTestKit.FillOnFloor(_occupancy, new Vector3(3f, 0f, 1f), new Vector3(3.2f, 2f, 5f));
            _world = new ArWorldGeometry(_occupancy.Snapshot);
            _world.SetPlayer(PlayerInSession);
            _world.Rebuild(Planes);
        }

        [Test]
        public void ZoneFollowsThePlayerWithoutRebuilding()
        {
            // Le mur est prolongé d'un bord à l'autre : deux zones de 15 et 14 colonnes de cases.
            WorldTestKit.FillOnFloor(_occupancy, new Vector3(3f, 0f, 0f), new Vector3(3.2f, 2f, 6f));
            _world.Rebuild(Planes);
            Assert.AreEqual(15 * 30 * 0.04f, _world.PlayableArea, 1e-3f);
            _world.SetPlayer(new Vector3(0.3f, 0.2f, 5.7f));
            Assert.AreEqual(15 * 30 * 0.04f, _world.PlayableArea, 1e-3f, "même zone");
            _world.SetPlayer(new Vector3(4.5f, 0.2f, 3f));
            Assert.AreEqual(14 * 30 * 0.04f, _world.PlayableArea, 1e-3f, "passé de l'autre côté");

            var results = new List<Vector3>();
            Assert.Greater(_world.FindSpawnPoints(new SpawnQuery(new Vector3(4.5f, 1.5f, 3f), 0f, 20f, 0.5f, false, 1000), results), 0);
            Assert.IsTrue(results.TrueForAll(p => p.X > 3.6f && p.Y == 0f));
            results.Clear();
            var cover = new CoverQuery(new Vector3(4.5f, 0f, 3f), 2f, new Vector3(1.5f, 1.6f, 3f), 1f, 4);
            Assert.AreEqual(4, _world.FindCoverPoints(in cover, results));
            Assert.AreEqual(3.3f, results[0].X, 1e-4f);

            // Collé au mur, au-dessus d'une case bloquée : la zone part de la case libre voisine.
            _world.SetPlayer(new Vector3(3.15f, 0.2f, 3f));
            Assert.AreEqual(14 * 30 * 0.04f, _world.PlayableArea, 1e-3f);
            _world.SetPlayer(new Vector3(40f, 0.2f, 3f));
            Assert.AreEqual(0f, _world.PlayableArea, "hors du sol détecté");
        }

        [Test]
        public void WithoutFloorNothingIsWalkableAndTheFrameIsTheSession()
        {
            var world = new ArWorldGeometry(_occupancy.Snapshot);
            world.SetPlayer(PlayerInSession);
            world.Rebuild(null);
            Assert.IsFalse(world.Frame.HasFloor);
            Assert.IsFalse(world.IsStale(0));
            Assert.AreEqual(0f, world.DetectedFloorArea);
            Assert.AreEqual(0f, world.PlayableArea);
            Assert.IsFalse(world.IsWalkable(new Vector3(1f, 0f, 1f)));
            Assert.AreEqual(0, world.FindSpawnPoints(new SpawnQuery(Vector3.Zero, 0f, 20f, 0f, false, 10), new List<Vector3>()));
            Assert.IsTrue(world.IsOccupied(new Vector3(3.05f, -0.25f, 3.05f)), "repère de la session tant qu'il n'y a pas de sol");
            Assert.Throws<ArgumentNullException>(() => new ArWorldGeometry(null));
        }

        [Test]
        public void FloorComesFromVoxelsWithoutPlaneAndOnlyMovesBeyondTheHysteresis()
        {
            WorldTestKit.FillFloor(_occupancy, Floor, 0f, 0f, 3f, 6f);
            var world = new ArWorldGeometry(_occupancy.Snapshot);
            world.SetPlayer(PlayerInSession);
            world.Rebuild(null);
            // Repli : centre de la couche de voxels du sol, tiré de 4 mm vers le haut par le pied du mur.
            Assert.AreEqual(Floor - 0.05f, world.Frame.FloorHeight, 0.01f);
            Assert.IsTrue(world.IsWalkable(new Vector3(1f, 0f, 1f)));
            Assert.AreEqual(18f, world.PlayableArea, 1e-3f);

            // Le plan arrive : 5 cm plus haut, au-delà des 2 cm d'hystérésis.
            world.Rebuild(Planes);
            Assert.AreEqual(Floor, world.Frame.FloorHeight);
            world.Rebuild(new[] { HorizontalPlane.FromBounds(Floor - 0.015f, 0f, 0f, 6f, 6f) });
            Assert.AreEqual(Floor, world.Frame.FloorHeight, "1,5 cm : le repère ne bouge pas");
            Assert.AreEqual(36f, world.DetectedFloorArea, 1e-3f, "le plan reste au niveau du sol");
            world.Rebuild(new[] { HorizontalPlane.FromBounds(Floor - 0.03f, 0f, 0f, 6f, 6f) });
            Assert.AreEqual(Floor - 0.03f, world.Frame.FloorHeight);

            // Les plans disparaissent (suivi perdu) : le sol connu est gardé.
            world.Rebuild(null);
            Assert.IsTrue(world.Frame.HasFloor);
        }

        [Test]
        public void RebuildIsRefusedWhileAThreeStepBuildIsUnderWay()
        {
            Assert.Throws<InvalidOperationException>(() => _world.Swap(), "rien à échanger");
            Assert.Throws<InvalidOperationException>(() => _world.BuildBack(), "rien de préparé");

            _world.PrepareBuild(Planes, 1);
            Assert.Throws<InvalidOperationException>(() => _world.Rebuild(Planes, 1), "préparée");
            Assert.Throws<InvalidOperationException>(() => _world.PrepareBuild(Planes, 1), "deux fois");
            Assert.Throws<InvalidOperationException>(() => _world.Swap(), "pas encore construite");
            _world.BuildBack();
            Assert.Throws<InvalidOperationException>(() => _world.Rebuild(Planes, 1), "construite, pas échangée");
            _world.Swap();
            _world.Rebuild(Planes, 2);
        }

        [Test]
        public void CancelledBuildKeepsTheQueryGridAndStaysStale()
        {
            float area = _world.PlayableArea;
            Assert.IsTrue(_world.IsStale(5), "nouvelle version des plans");
            _world.PrepareBuild(Planes, 5);
            Assert.IsFalse(_world.IsStale(5), "préparée avec ces plans, occupation inchangée");

            // BuildBack a échoué : la construction est abandonnée et sera relancée.
            _world.CancelBuild();
            Assert.IsTrue(_world.IsStale(5), "à relancer");
            WorldTestKit.FillOnFloor(_occupancy, new Vector3(0.4f, 0f, 0.4f), new Vector3(1f, 1f, 1f));
            _world.PrepareBuild(Planes, 5);
            _world.CancelBuild();
            Assert.AreEqual(area, _world.PlayableArea, "grille des requêtes d'avant");
            _world.Rebuild(Planes, 5);
            Assert.IsFalse(_world.IsStale(5));
            Assert.Less(_world.PlayableArea, area);
        }

        [Test]
        public void CoverQueriesDoNotAllocateAfterTheFirst()
        {
            var results = new List<Vector3>(64);
            var cover = new CoverQuery(new Vector3(2.5f, 0f, 3f), 2f, new Vector3(4.5f, 1.6f, 3f), 1f, 32);
            Assert.Greater(_world.FindCoverPoints(in cover, results), 0);
            results.Clear();
            long before = GC.GetAllocatedBytesForCurrentThread();
            int found = 0;
            for (int n = 0; n < 50; n++)
            {
                found += _world.FindCoverPoints(in cover, results);
                results.Clear();
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Greater(found, 0);
            Assert.AreEqual(0, allocated);
        }

        [Test]
        public void HotQueriesDoNotAllocate()
        {
            WorldTestKit.FillFloor(_occupancy, Floor, 0f, 0f, 6f, 6f);
            _world.Rebuild(Planes);
            var far = new Vector3(4.55f, 1.05f, 3.05f);
            Vector3 down = Vector3.Normalize(new Vector3(1f, -1f, 0.2f));

            // Premier tour pour le code compilé à la demande, mesure sur le second.
            int hits = 0;
            long allocated = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int n = 0; n < 200; n++)
                {
                    hits += _world.Raycast(Eye, Vector3.UnitX, 10f, out _) ? 1 : 0;
                    hits += _world.Raycast(Eye, down, 10f, out _) ? 1 : 0;
                    hits += _world.IsLineClear(Eye, far) ? 0 : 1;
                    hits += _world.IsOccupied(far) ? 0 : 1;
                    hits += _world.IsWalkable(far) ? 1 : 0;
                }

                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }

            Assert.AreEqual(2 * 200 * 5, hits);
            Assert.AreEqual(0, allocated);
        }
    }
}
