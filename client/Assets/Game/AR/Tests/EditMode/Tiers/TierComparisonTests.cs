using System.Collections.Generic;
using System.Numerics;
using Game.AR.World;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Niveaux A, B et C sur les mêmes pièces synthétiques (spec, section 4 : au niveau C,
    /// « couverture derrière murs et grands meubles seulement »). Chaque règle de jeu qui lit la
    /// géométrie est comparée : couverture (<c>IsLineClear</c>, section 4, règle de couverture),
    /// visée et tir du joueur (<c>Raycast</c>), navigation et surface jouable.
    /// </summary>
    public sealed class TierComparisonTests
    {
        static readonly Vector3 Player = new Vector3(0f, 1.6f, -2f);
        static Room _room;

        /// <summary>Salon : murs, bibliothèque, canapé, table basse, un passant et une caisse basse.</summary>
        sealed class Room
        {
            public Room()
            {
                Scene = new TierScene(-2.4f, -2.6f, 2.4f, 2.6f, Player);
                Scene.AddBox(new Vector3(-2.4f, 0f, 0.8f), new Vector3(-1.2f, 2f, 1.2f), true); // bibliothèque
                Scene.AddBox(new Vector3(-1f, 0f, 1.6f), new Vector3(1f, 0.8f, 2.6f), true); // canapé
                Scene.AddBox(new Vector3(-0.6f, 0f, -0.4f), new Vector3(0.6f, 0.75f, 0.4f), true); // table
                Scene.AddBox(new Vector3(0.8f, 0f, -0.4f), new Vector3(1.2f, 1.7f, -0.1f), false); // passant
                Scene.AddBox(new Vector3(-1.6f, 0f, -1.2f), new Vector3(-1.2f, 0.3f, -0.8f), true); // caisse de 30 cm
                Scene.A.ScanEverywhere();
                Scene.B.ScanEverywhere();
                Fake = Scene.A.Fake;
                A = Scene.A.BuildWorld();
                B = Scene.B.BuildWorld();
                C = Scene.BuildC();
            }

            public TierScene Scene { get; }

            public IWorldGeometry Fake { get; }

            public ArWorldGeometry A { get; }

            public ArWorldGeometry B { get; }

            public ArWorldGeometry C { get; }

            public IEnumerable<(string Name, IWorldGeometry World)> All()
            {
                yield return ("référence", Fake);
                yield return ("A", A);
                yield return ("B", B);
                yield return ("C", C);
            }
        }

        static Room Living => _room ??= new Room();

        [TestCase(0f, 1.6f, -2f, -2f, 1f, 1.8f, TestName = "Derrière la bibliothèque")]
        [TestCase(0f, 0.5f, -1.2f, 0f, 0.5f, 1f, TestName = "Accroupi derrière la table")]
        public void WallsAndLargeFurnitureCoverInEveryTier(float ax, float ay, float az, float bx, float by, float bz)
        {
            var camera = new Vector3(ax, ay, az);
            var muzzle = new Vector3(bx, by, bz);
            foreach ((string name, IWorldGeometry world) in Living.All())
            {
                Assert.IsFalse(world.IsLineClear(muzzle, camera), name);
            }
        }

        [TestCase(-1.8f, 1.4f, -2.2f, 1.8f, 1.4f, -1f)]
        [TestCase(0f, 1.5f, -2f, 0f, 1.5f, 1f)]
        [TestCase(-2f, 1.2f, -2f, 2f, 1.2f, -1.2f)]
        public void OpenLinesStayClearInEveryTier(float ax, float ay, float az, float bx, float by, float bz)
        {
            foreach ((string name, IWorldGeometry world) in Living.All())
            {
                Assert.IsTrue(world.IsLineClear(new Vector3(ax, ay, az), new Vector3(bx, by, bz)), name);
            }
        }

        [Test]
        public void APasserbyCoversOnlyWithDepth()
        {
            var camera = new Vector3(1.05f, 1.2f, -1.5f);
            var muzzle = new Vector3(1.05f, 1.2f, 1.4f);
            Assert.IsFalse(Living.Fake.IsLineClear(muzzle, camera), "référence");
            Assert.IsFalse(Living.A.IsLineClear(muzzle, camera), "A");
            Assert.IsFalse(Living.B.IsLineClear(muzzle, camera), "B");
            Assert.IsTrue(Living.C.IsLineClear(muzzle, camera), "C : la détection de plans ne voit pas les passants");
        }

        [Test]
        public void ShotsStopOnWallsInEveryTierAndCrossPasserbyOnlyInC()
        {
            Vector3 toShelf = Vector3.Normalize(new Vector3(-2f, 1f, 1.8f) - Player);
            Assert.IsTrue(Living.Fake.Raycast(Player, toShelf, 10f, out GeometryHit shelf));
            foreach ((string name, IWorldGeometry world) in Living.All())
            {
                Assert.IsTrue(world.Raycast(Player, toShelf, 10f, out GeometryHit hit), name);
                Assert.AreEqual(shelf.Distance, hit.Distance, 0.2f, name);
            }

            var eye = new Vector3(1.05f, 1.2f, -1.5f);
            Assert.IsTrue(Living.Fake.Raycast(eye, Vector3.UnitZ, 10f, out GeometryHit passerby));
            Assert.IsTrue(Living.A.Raycast(eye, Vector3.UnitZ, 10f, out GeometryHit a));
            Assert.IsTrue(Living.B.Raycast(eye, Vector3.UnitZ, 10f, out GeometryHit b));
            Assert.IsTrue(Living.C.Raycast(eye, Vector3.UnitZ, 10f, out GeometryHit c));
            Assert.AreEqual(passerby.Distance, a.Distance, 0.2f, "A s'arrête sur le passant");
            Assert.AreEqual(passerby.Distance, b.Distance, 0.2f, "B s'arrête sur le passant");
            Assert.AreEqual(4.1f, c.Distance, 0.2f, "C traverse le passant jusqu'au mur du fond");
        }

        [Test]
        public void LowObjectsBlockWalkingOnlyWithDepth()
        {
            var crate = new Vector3(-1.4f, 0f, -1f);
            Assert.IsFalse(Living.Fake.IsWalkable(crate), "référence");
            Assert.IsFalse(Living.A.IsWalkable(crate), "A");
            Assert.IsFalse(Living.B.IsWalkable(crate), "B");
            Assert.IsTrue(Living.C.IsWalkable(crate), "C : une caisse de 30 cm ne donne aucun plan");
            var table = new Vector3(0f, 0f, 0f);
            foreach ((string name, IWorldGeometry world) in Living.All())
            {
                Assert.IsFalse(world.IsWalkable(table), name + " : la table bloque sa case");
            }
        }

        [Test]
        public void TierCKeepsThePlayableAreaAndSpawnPoints()
        {
            float reference = Living.Fake.PlayableArea;
            Assert.That(Living.C.PlayableArea, Is.InRange(0.95f * reference, 1.15f * reference));
            Assert.That(Living.B.PlayableArea, Is.InRange(0.9f * reference, 1.1f * reference));
            var points = new List<Vector3>();
            var query = new SpawnQuery(Player, 3f, 12f, 0.5f, true, 16);
            Assert.Greater(Living.C.FindSpawnPoints(query, points), 0);
            foreach (Vector3 point in points)
            {
                // Limite du niveau C : la caisse basse et le passant n'existent pas pour lui.
                bool undetected = Within(point, -1.6f, -1.2f, -1.2f, -0.8f) || Within(point, 0.8f, -0.4f, 1.2f, -0.1f);
                Assert.IsTrue(Living.Fake.IsWalkable(point) || undetected, "point d'apparition du niveau C sur une case libre : " + point);
            }
        }

        static bool Within(Vector3 point, float minX, float minZ, float maxX, float maxZ)
        {
            const float Margin = 0.5f;
            return point.X > minX - Margin && point.X < maxX + Margin && point.Z > minZ - Margin && point.Z < maxZ + Margin;
        }

        [Test]
        public void BDoesNotKnowAFarWallItNeverCameClose()
        {
            // Couloir de 8 m scanné seulement depuis son premier mètre : le mur du fond est à
            // 6,9 à 7,5 m, au-delà de la portée de B, en deçà de celle de A.
            var scene = new TierScene(-0.6f, -4f, 0.6f, 4f, new Vector3(0f, 1.6f, -3.5f));
            for (float z = -3.5f; z <= -2.85f; z += 0.2f)
            {
                scene.A.Sweep(new Vector3(0f, 1.5f, z));
                scene.B.Sweep(new Vector3(0f, 1.5f, z));
            }

            ArWorldGeometry a = scene.A.BuildWorld();
            ArWorldGeometry b = scene.B.BuildWorld();
            ArWorldGeometry c = scene.BuildC();
            int lines = 0;
            int blockedA = 0;
            int blockedB = 0;
            int blockedC = 0;
            for (float x = -0.45f; x <= 0.45f; x += 0.15f)
            {
                for (float y = 0.6f; y <= 1.8f; y += 0.3f)
                {
                    var camera = new Vector3(0f, 1.6f, -3.5f);
                    var beyond = new Vector3(x, y, 4.6f);
                    lines++;
                    blockedA += a.IsLineClear(camera, beyond) ? 0 : 1;
                    blockedB += b.IsLineClear(camera, beyond) ? 0 : 1;
                    blockedC += c.IsLineClear(camera, beyond) ? 0 : 1;
                }
            }

            Assert.AreEqual(lines, blockedC, "C : le plan du mur du fond");
            Assert.That(blockedA, Is.GreaterThanOrEqualTo(lines * 8 / 10), "A");
            Assert.AreEqual(0, blockedB, "B : mur hors de portée, inconnu");
        }
    }
}
