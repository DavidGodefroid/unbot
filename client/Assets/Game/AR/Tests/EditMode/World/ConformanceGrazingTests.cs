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
    /// Régression de l'érosion rasante (ADR 0003, point 11) : dans le couloir scanné en pose
    /// décalée, le mur de gauche ne mord que de 3 cm sur ses voxels et les vues le long du
    /// couloir le vidaient. La couverture n'est réelle que si aucun rayon ne traverse ce mur.
    /// Les seuils sont fixés d'après les valeurs mesurées, rappelées dans chaque test.
    /// </summary>
    public sealed class ConformanceGrazingTests
    {
        /// <summary>Tire des rayons de l'intérieur du couloir vers ses deux murs latéraux et
        /// compte ceux qui les traversent : la géométrie AR ne touche rien, ou touche plus de
        /// 15 cm derrière le mur de la référence.</summary>
        internal static void RaysThroughTheSideWalls(SyntheticScan scan, ArWorldGeometry world, out double left, out double right)
        {
            int[] rays = new int[2];
            int[] through = new int[2];
            uint seed = 99u;
            for (int n = 0; n < 4000; n++)
            {
                float x = scan.MinX + 0.25f + (ConformanceRoom.Next(ref seed) * (scan.MaxX - scan.MinX - 0.5f));
                float y = 0.4f + (ConformanceRoom.Next(ref seed) * 1.4f);
                float z = scan.MinZ + 0.25f + (ConformanceRoom.Next(ref seed) * (scan.MaxZ - scan.MinZ - 0.5f));
                float yaw = ConformanceRoom.Next(ref seed) * 2f * MathF.PI;
                float pitch = (ConformanceRoom.Next(ref seed) - 0.5f) * 0.6f;
                var origin = new Vector3(x, y, z);
                var direction = new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw));
                if (!scan.Fake.Raycast(origin, direction, 10f, out GeometryHit reference))
                {
                    continue;
                }

                int side = MathF.Abs(reference.Point.X - scan.MinX) < 0.01f ? 0 : MathF.Abs(reference.Point.X - scan.MaxX) < 0.01f ? 1 : -1;
                if (side < 0)
                {
                    continue;
                }

                bool hit = world.Raycast(origin, direction, 10f, out GeometryHit found);
                rays[side]++;
                through[side] += !hit || found.Distance > reference.Distance + 0.15f ? 1 : 0;
            }

            Assert.Greater(rays[0], 500, "rayons vers le mur de gauche");
            Assert.Greater(rays[1], 500, "rayons vers le mur de droite");
            left = (double)through[0] / rays[0];
            right = (double)through[1] / rays[1];
        }

        static SyntheticScan ScannedCorridor(bool shifted, IntegrationRule rule, float noise)
        {
            SyntheticScan scan = SyntheticScan.Corridor(
                shifted ? SyntheticScan.OffLattice : Vector3.Zero,
                shifted ? ConformanceRoom.ShiftedFloor : 0f,
                new OccupancySettings { Rule = rule });
            scan.Noise = noise;
            scan.ScanEverywhere();
            return scan;
        }

        // Mesuré : un rayon sur 1 700 environ à travers le mur de gauche du couloir décalé
        // (0,06 %), aucun ailleurs ; surface jouable 1,000 fois celle de la référence (0,988
        // dans le couloir aligné avec un bruit de ± 1 cm) ; 20 ou 21 points d'apparition.
        [TestCase(false, 0f)]
        [TestCase(true, 0f)]
        [TestCase(false, 0.01f)]
        [TestCase(true, 0.01f)]
        public void NoRayGoesThroughTheSideWallsOfTheCorridor(bool shifted, float noise)
        {
            SyntheticScan scan = ScannedCorridor(shifted, IntegrationRule.SurfaceAware, noise);
            ArWorldGeometry world = scan.BuildWorld();
            RaysThroughTheSideWalls(scan, world, out double left, out double right);
            var spawns = new List<Vector3>();
            world.FindSpawnPoints(new SpawnQuery(scan.Player, 3f, 12f, 0.5f, true, 256), spawns);
            float area = world.PlayableArea / scan.Fake.PlayableArea;
            Console.WriteLine($"couloir décalé={shifted} bruit={noise} : rayons à travers le mur de gauche {left:P2}, de droite {right:P2}, surface jouable {area:F3}, {spawns.Count} points d'apparition");
            Assert.LessOrEqual(left, 0.005, "mur de gauche");
            Assert.LessOrEqual(right, 0.005, "mur de droite");

            // Boucher les murs ne doit pas les épaissir : le couloir garde sa surface et ses
            // points d'apparition, même quand le bruit pousse des mesures devant les faces.
            Assert.That(area, Is.InRange(0.95f, 1.05f), "surface jouable");
            Assert.GreaterOrEqual(spawns.Count, 18, "points d'apparition");
        }

        // Mesuré, rayons à travers le mur de gauche : 57,9 % à la lettre, 17,1 % quand le touché
        // protège (0,06 % avec la règle par défaut) ; aucun à travers celui
        // de droite. Ce test garde la preuve que la mesure ci-dessus voit le défaut, que la
        // lecture littérale reste disponible par le réglage, et que protéger les voxels touchés
        // ne suffit pas.
        [TestCase(IntegrationRule.Literal, 0.4)]
        [TestCase(IntegrationRule.HitProtects, 0.05)]
        public void OtherRulesStillLetRaysThroughTheWallThatBarelyBitesItsVoxels(IntegrationRule rule, double minLeft)
        {
            SyntheticScan scan = ScannedCorridor(true, rule, 0f);
            RaysThroughTheSideWalls(scan, scan.BuildWorld(), out double left, out double right);
            Console.WriteLine($"couloir décalé, {rule} : rayons à travers le mur de gauche {left:P2}, de droite {right:P2}");
            Assert.GreaterOrEqual(left, minLeft);
            Assert.LessOrEqual(right, 0.005, "le mur de droite mord de 7 cm : il tient");
        }
    }
}
