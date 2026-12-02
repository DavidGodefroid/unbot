using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Tirs au pied des obstacles : <see cref="ArWorldGeometry.Raycast"/> ne remplace par le sol
    /// que des voxels du sol nu, jamais le pied d'un mur ou d'un muret. Les voxels sont posés à
    /// la main ; <see cref="FakeWorldGeometry"/> sert de référence, dans le repère du jeu.
    /// </summary>
    public sealed class RaycastFootTests
    {
        const float Voxel = WorldTestKit.Voxel;
        const float Floor = WorldTestKit.Floor;

        /// <summary>Sol mesuré sur deux couches de voxels, de part et d'autre de y = 0 : le
        /// bruit de profondeur remplit l'une ou l'autre.</summary>
        static void FillFloor(OccupancyGrid grid, float minX, float minZ, float maxX, float maxZ)
        {
            WorldTestKit.FillOnFloor(grid, new Vector3(minX, -Voxel, minZ), new Vector3(maxX, Voxel, maxZ));
        }

        static ArWorldGeometry Build(OccupancyGrid grid, float minX, float minZ, float maxX, float maxZ)
        {
            var world = new ArWorldGeometry(grid.Snapshot);
            world.SetPlayer(new Vector3(0f, Floor + 1.5f, 0f));
            world.Rebuild(new[] { HorizontalPlane.FromBounds(Floor, minX, minZ, maxX, maxZ) });
            return world;
        }

        /// <summary>Tire depuis des caméras à 0,9–1,6 m vers le pied de la face avant de
        /// l'obstacle (z = <paramref name="faceZ"/>, y de 0,5 à 30 cm) et compare à la
        /// référence. Rend le nombre de rayons qui touchent l'obstacle dans la référence.</summary>
        static int ShootAtTheFoot(FakeWorldGeometry fake, ArWorldGeometry world, float faceZ, out float worstBehind, out float worstAxisGap)
        {
            int rays = 0;
            worstBehind = float.NegativeInfinity;
            worstAxisGap = 0f;
            for (float height = 0.9f; height <= 1.601f; height += 0.07f)
            {
                for (float cameraX = -0.6f; cameraX <= 0.61f; cameraX += 0.3f)
                {
                    for (float targetX = -0.87f; targetX <= 0.9f; targetX += 0.11f)
                    {
                        for (float targetY = 0.005f; targetY <= 0.3f; targetY += 0.021f)
                        {
                            var origin = new Vector3(cameraX, height, 0.03f);
                            Vector3 direction = Vector3.Normalize(new Vector3(targetX, targetY, faceZ) - origin);
                            Assert.IsTrue(fake.Raycast(origin, direction, 20f, out GeometryHit reference));
                            if (MathF.Abs(reference.Point.Z - faceZ) > 1e-3f)
                            {
                                continue;
                            }

                            rays++;
                            Assert.IsTrue(world.Raycast(origin, direction, 20f, out GeometryHit hit), "le rayon doit toucher l'obstacle");
                            Vector3 gap = Vector3.Abs(hit.Point - reference.Point);
                            worstBehind = MathF.Max(worstBehind, hit.Distance - reference.Distance);
                            worstAxisGap = MathF.Max(worstAxisGap, MathF.Max(gap.X, MathF.Max(gap.Y, gap.Z)));
                        }
                    }
                }
            }

            return rays;
        }

        // Mesuré avant la correction : 3 081 rayons sur 4 951 touchaient derrière le panneau,
        // jusqu'à 0,46 m. Le panneau fait 5 cm d'épaisseur : il occupe une couche de voxels, posé
        // sur une limite de case de navigation (z = 2,0) ou au milieu d'une case (z = 2,1).
        [TestCase(2.0f)]
        [TestCase(2.1f)]
        public void RayAimedAtTheFootOfAThinPanelStopsAtThePanel(float faceZ)
        {
            var fake = new FakeWorldGeometry(-3f, -1f, 3f, 6f);
            fake.AddBox(new Vector3(-1f, 0f, faceZ), new Vector3(1f, 1.2f, faceZ + 0.05f));
            var grid = new OccupancyGrid();
            FillFloor(grid, -3f, -1f, 3f, 6f);
            WorldTestKit.FillOnFloor(grid, new Vector3(-1f, 0f, faceZ), new Vector3(1f, 1.2f, faceZ + Voxel));
            ArWorldGeometry world = Build(grid, -3f, -1f, 3f, 6f);

            int rays = ShootAtTheFoot(fake, world, faceZ, out float worstBehind, out float worstAxisGap);
            Console.WriteLine($"panneau en z = {faceZ} : {rays} rayons au pied, au pire {worstBehind * 100f:F1} cm derrière la référence, écart par axe {worstAxisGap * 100f:F1} cm");
            Assert.Greater(rays, 3000);
            Assert.LessOrEqual(worstBehind, 1e-3f, "aucun impact derrière le panneau");
            Assert.LessOrEqual(worstAxisGap, Voxel + 1e-3f, "impact à un voxel près de la référence, pour tous les rayons");

            // Devant le panneau, le sol nu est toujours rendu à y = 0 exactement.
            var eye = new Vector3(0.2f, 1.4f, 0f);
            Vector3 down = Vector3.Normalize(new Vector3(0.1f, 0f, 1.3f) - eye);
            Assert.IsTrue(world.Raycast(eye, down, 20f, out GeometryHit floorHit));
            Assert.IsTrue(fake.Raycast(eye, down, 20f, out GeometryHit floorReference));
            Assert.AreEqual(0f, floorHit.Point.Y, 1e-4f);
            Assert.AreEqual(floorReference.Distance, floorHit.Distance, 1e-3f);
        }

        // Mesuré avant la correction, avec un plan de sol qui déborde derrière le mur : impacts
        // jusqu'à 6,44 m derrière la référence. Mur de 20 cm ; la profondeur n'a mesuré le sol
        // que devant lui.
        [TestCase(3f)]
        [TestCase(6f)]
        [TestCase(10f)]
        [TestCase(6.1f)]
        public void RayAimedAtTheFootOfAWallNeverLandsOnTheFloorPlaneBehindIt(float faceZ)
        {
            var fake = new FakeWorldGeometry(-3f, -1f, 3f, faceZ + 8f);
            fake.AddBox(new Vector3(-3f, 0f, faceZ), new Vector3(3f, 2.5f, faceZ + 0.2f));
            var grid = new OccupancyGrid();
            FillFloor(grid, -3f, -1f, 3f, faceZ);
            WorldTestKit.FillOnFloor(grid, new Vector3(-3f, 0f, faceZ), new Vector3(3f, 2.5f, faceZ + 0.2f));
            ArWorldGeometry world = Build(grid, -3f, -1f, 3f, faceZ + 8f);
            Assert.IsTrue(world.Navigation.IsOnFloor(world.Navigation.Coord(0.1f), world.Navigation.Coord(faceZ + 1f)), "le plan déborde derrière le mur");

            int rays = ShootAtTheFoot(fake, world, faceZ, out float worstBehind, out float worstAxisGap);
            Console.WriteLine($"mur à {faceZ} m : {rays} rayons au pied, au pire {worstBehind * 100f:F1} cm derrière la référence, écart par axe {worstAxisGap * 100f:F1} cm");
            Assert.Greater(rays, 3000);
            Assert.LessOrEqual(worstBehind, 1e-3f, "aucun impact derrière le mur");
            Assert.LessOrEqual(worstAxisGap, Voxel + 1e-3f);
        }

        [Test]
        public void HoleInTheSecondLayerOfAWallStillStopsTheRay()
        {
            // La couche 10–20 cm du mur n'a pas été mesurée : la colonne n'est pas pleine juste
            // au-dessus du sol, mais la case de navigation porte le mur.
            var grid = new OccupancyGrid();
            FillFloor(grid, -3f, -1f, 3f, 4f);
            WorldTestKit.FillOnFloor(grid, new Vector3(-3f, 0f, 4f), new Vector3(3f, 0.1f, 4.1f));
            WorldTestKit.FillOnFloor(grid, new Vector3(-3f, 0.3f, 4f), new Vector3(3f, 2f, 4.1f));
            ArWorldGeometry world = Build(grid, -3f, -1f, 3f, 12f);
            var eye = new Vector3(0.05f, 0.9f, 0f);
            Vector3 direction = Vector3.Normalize(new Vector3(0.05f, 0.04f, 4f) - eye);
            Assert.IsTrue(world.Raycast(eye, direction, 20f, out GeometryHit hit));
            Assert.LessOrEqual(hit.Point.Z, 4f + 1e-3f, "arrêté au pied du mur");
            Assert.GreaterOrEqual(hit.Point.Z, 4f - Voxel - 1e-3f);
        }

        [Test]
        public void KerbBelowTheNavigationSliceStillStopsTheRay()
        {
            // Bordure de 20 cm de haut : sous la tranche de navigation, donc sa case reste
            // libre ; c'est la colonne pleine au-dessus de la bande du sol qui en fait un obstacle.
            var fake = new FakeWorldGeometry(-3f, -1f, 3f, 12f);
            fake.AddBox(new Vector3(-3f, 0f, 4f), new Vector3(3f, 0.2f, 4.2f));
            var grid = new OccupancyGrid();
            FillFloor(grid, -3f, -1f, 3f, 4f);
            WorldTestKit.FillOnFloor(grid, new Vector3(-3f, 0f, 4f), new Vector3(3f, 0.2f, 4.2f));
            ArWorldGeometry world = Build(grid, -3f, -1f, 3f, 12f);
            Assert.IsTrue(world.IsWalkable(new Vector3(0.1f, 0f, 4.1f)), "la bordure ne bloque pas la navigation");

            int rays = ShootAtTheFoot(fake, world, 4f, out float worstBehind, out float worstAxisGap);
            Console.WriteLine($"bordure de 20 cm : {rays} rayons au pied, au pire {worstBehind * 100f:F1} cm derrière la référence, écart par axe {worstAxisGap * 100f:F1} cm");
            Assert.Greater(rays, 2000);
            Assert.LessOrEqual(worstBehind, 1e-3f);
            Assert.LessOrEqual(worstAxisGap, Voxel + 1e-3f);
        }

        [Test]
        public void RobotBehindALowWallCannotBeShotInTheFeet()
        {
            BalanceConfig balance = BalanceLoader.LoadFromDirectory(BalanceDirectory());
            WeaponConfig weapon = balance.Weapons.All[0];

            // Muret de 1,2 m à 6 m, robot juste derrière, joueur accroupi : la ligne de tir vers
            // les pieds du robot entre dans le muret à 7 cm du sol.
            var robot = new ShotTarget(7u, new Vector3(0f, 0f, 6.5f), 0.3f, 1f, new Vector3(0f, 0.8f, 6.5f), 0.1f, true);
            var targets = new[] { robot };
            var eye = new Vector3(0f, 0.9f, 0f);
            Vector3 atTheFeet = Vector3.Normalize(new Vector3(0f, 0.02f, 6.4f) - eye);

            var open = new OccupancyGrid();
            FillFloor(open, -3f, -1f, 3f, 9f);
            ShotResult withoutWall = ShotResolver.Resolve(Build(open, -3f, -1f, 3f, 9f), eye, atTheFeet, 30f, targets, balance.Weapons, weapon);
            Assert.AreEqual(ShotHitKind.Robot, withoutWall.Kind, "sans muret, le même tir touche le robot");

            var walled = new OccupancyGrid();
            FillFloor(walled, -3f, -1f, 3f, 9f);
            WorldTestKit.FillOnFloor(walled, new Vector3(-2f, 0f, 6f), new Vector3(2f, 1.2f, 6.2f));
            ArWorldGeometry world = Build(walled, -3f, -1f, 3f, 9f);
            ShotResult shot = ShotResolver.Resolve(world, eye, atTheFeet, 30f, targets, balance.Weapons, weapon);
            Assert.AreEqual(ShotHitKind.World, shot.Kind, "le muret arrête le tir");
            Assert.LessOrEqual(shot.Point.Z, 6f + 1e-3f);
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

            Assert.Fail("dossier balance/ introuvable au-dessus de " + sourceFile);
            return null;
        }
    }
}
