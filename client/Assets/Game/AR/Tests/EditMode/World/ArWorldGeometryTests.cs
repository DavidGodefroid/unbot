using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// <see cref="ArWorldGeometry"/> sur une scène posée à la main, dans une session dont le sol
    /// est à y = -1,3 m : sol de 6 × 6 m, mur de 2 m de haut le long de x = 3, de z = 1 à z = 5.
    /// </summary>
    public sealed class ArWorldGeometryTests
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
        public void EverythingIsExpressedWithTheFloorAtHeightZero()
        {
            IWorldGeometry world = _world;
            Assert.IsTrue(_world.Frame.HasFloor);
            Assert.AreEqual(Floor, _world.Frame.FloorHeight);
            Assert.AreEqual(1.6f, _world.Frame.ToGame(PlayerInSession).Y, 1e-5f);
            Assert.AreEqual(0.2f, world.NavCellSize);
            Assert.AreEqual(36f, world.DetectedFloorArea, 1e-3f);
            Assert.AreEqual(36f - (20 * 0.04f), world.PlayableArea, 1e-3f);

            Assert.IsTrue(world.IsOccupied(new Vector3(3.05f, 1.05f, 3.05f)));
            Assert.IsTrue(world.IsOccupied(new Vector3(3.05f, 0.05f, 3.05f)), "pied du mur, à y = 0");
            Assert.IsFalse(world.IsOccupied(new Vector3(3.05f, 2.05f, 3.05f)), "au-dessus du mur");
            Assert.IsFalse(world.IsOccupied(new Vector3(3.05f, -1.25f, 3.05f)), "pas de décalage dans l'autre sens");
            Assert.IsTrue(world.IsWalkable(new Vector3(1f, 0f, 1f)));
            Assert.IsTrue(world.IsWalkable(new Vector3(1f, 7f, 1f)), "la hauteur du point ne compte pas");
            Assert.IsFalse(world.IsWalkable(new Vector3(3.1f, 0f, 3f)));
            Assert.IsFalse(world.IsWalkable(new Vector3(-0.1f, 0f, 3f)));

            Assert.IsFalse(world.IsLineClear(Eye, new Vector3(4.55f, 1.05f, 3.05f)), "à travers le mur");
            Assert.IsTrue(world.IsLineClear(new Vector3(1.55f, 2.25f, 3.05f), new Vector3(4.55f, 2.25f, 3.05f)), "par-dessus");
            Assert.IsTrue(world.IsLineClear(Eye, new Vector3(4.55f, 1.05f, -1.45f)), "par le bout du mur");

            Assert.IsTrue(world.Raycast(Eye, Vector3.UnitX, 10f, out GeometryHit hit));
            Assert.AreEqual(1.45f, hit.Distance, 1e-4f);
            Assert.AreEqual(Eye.Y, hit.Point.Y, 1e-5f, "le point d'impact est dans le repère du jeu");
            Assert.AreEqual(3f, hit.Point.X, 1e-4f);
            Assert.IsFalse(world.Raycast(Eye, Vector3.UnitX, 1.4f, out _));
        }

        [Test]
        public void DetectedFloorStopsDescendingRaysAtHeightZero()
        {
            // Sans voxel de sol (plan seul), puis avec le sol mesuré par la profondeur.
            for (int pass = 0; pass < 2; pass++)
            {
                Assert.IsTrue(_world.Raycast(Eye, -Vector3.UnitY, 10f, out GeometryHit down), "passe " + pass);
                Assert.AreEqual(Eye.Y, down.Distance, 1e-5f);
                Assert.AreEqual(new Vector3(Eye.X, 0f, Eye.Z), down.Point);

                // Rayon rasant : 45° vers le bas, direction non normalisée.
                Assert.IsTrue(_world.Raycast(Eye, new Vector3(0f, -2f, -2f), 10f, out GeometryHit slanted));
                Assert.AreEqual(Eye.Y * MathF.Sqrt(2f), slanted.Distance, 1e-4f);
                Assert.AreEqual(0f, slanted.Point.Y);
                Assert.AreEqual(Eye.Z - Eye.Y, slanted.Point.Z, 1e-4f);
                Assert.IsFalse(_world.Raycast(Eye, -Vector3.UnitY, 1.5f, out _), "portée trop courte");

                // Le mur est touché avant le sol qui est derrière lui.
                Assert.IsTrue(_world.Raycast(Eye, Vector3.Normalize(new Vector3(1f, -0.5f, 0f)), 10f, out GeometryHit wall));
                Assert.AreEqual(3f, wall.Point.X, 1e-3f);
                Assert.Greater(wall.Point.Y, 0.5f);

                WorldTestKit.FillFloor(_occupancy, Floor, 0f, 0f, 6f, 6f);
                _world.Rebuild(Planes);
            }

            // Hors du sol détecté, rien n'arrête le rayon ; vers le haut non plus.
            Assert.IsFalse(_world.Raycast(new Vector3(-3f, 1f, 3f), -Vector3.UnitY, 10f, out _));
            Assert.IsFalse(_world.Raycast(Eye, Vector3.UnitY, 10f, out _));
            Assert.IsFalse(_world.Raycast(Eye, Vector3.Zero, 10f, out _));
        }

        [Test]
        public void QueriesKeepTheirAnswersUntilTheSwap()
        {
            var door = new Vector3(4.5f, 0f, 0.5f);
            Assert.IsTrue(_world.IsWalkable(door));
            Assert.IsFalse(_world.IsStale(0));
            Assert.IsTrue(_world.IsStale(1), "les plans ont changé");

            WorldTestKit.FillOnFloor(_occupancy, new Vector3(3f, 0f, 0f), new Vector3(6f, 2f, 1f));
            Assert.IsTrue(_world.IsStale(0), "l'occupation a changé");
            NavigationGrid before = _world.Navigation;
            _world.PrepareBuild(Planes, 3);
            _world.BuildBack();
            Assert.AreSame(before, _world.Navigation);
            Assert.IsTrue(_world.IsWalkable(door), "pas avant l'échange");
            Assert.AreEqual(35.2f, _world.PlayableArea, 1e-3f);

            _world.Swap();
            Assert.AreNotSame(before, _world.Navigation);
            Assert.IsFalse(_world.IsWalkable(door));
            Assert.AreEqual(35.2f - (15 * 5 * 0.04f), _world.PlayableArea, 1e-3f);
            Assert.AreEqual(3, _world.PlanesVersion);
            Assert.IsFalse(_world.IsStale(3));
        }

        [Test]
        public void ObstacleThatAppearsThenDisappearsIsFollowedByNavigation()
        {
            var spot = new Vector3(1.5f, 0f, 1.5f);
            float open = _world.PlayableArea;
            WorldTestKit.FillOnFloor(_occupancy, new Vector3(1.4f, 0.4f, 1.4f), new Vector3(1.6f, 1.2f, 1.6f));
            Assert.IsTrue(_world.IsWalkable(spot), "la navigation attend sa reconstruction");
            Assert.IsTrue(_world.IsOccupied(new Vector3(1.5f, 0.85f, 1.5f)), "l'occupation, elle, est déjà à jour");
            _world.Rebuild(Planes);
            Assert.IsFalse(_world.IsWalkable(spot));
            Assert.AreEqual(open - 0.04f, _world.PlayableArea, 1e-3f);

            WorldTestKit.Empty(_occupancy, new Vector3(1.4f, Floor + 0.4f, 1.4f), new Vector3(1.6f, Floor + 1.2f, 1.6f));
            _world.Rebuild(Planes);
            Assert.IsTrue(_world.IsWalkable(spot));
            Assert.AreEqual(open, _world.PlayableArea, 1e-3f);
        }
    }
}
