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
    /// Bancs de robustesse du couloir (ADR 0003, point 11) : bruit de profondeur gaussien, que
    /// le bruit uniforme borné des autres tests ne représente pas (sa queue pousse des mesures
    /// bien devant les faces), et second trajet de scan. Les seuils sont fixés d'après les
    /// valeurs mesurées, rappelées dans chaque test.
    /// </summary>
    public sealed class ConformanceNoiseTests
    {
        const int Shifts = 10;

        /// <summary>Graine du bruit de <see cref="SyntheticScan"/> avant ce lot.</summary>
        const uint Seed = 20261201u;

        /// <summary>Décalage n du couloir : X et Z avancent de 1 cm et 1,3 cm par décalage, ce
        /// qui fait parcourir aux murs dix positions différentes dans leurs voxels.</summary>
        static Vector3 Shift(int n)
        {
            return new Vector3(0.01f * n, 0f, 0.013f * n);
        }

        static void Measure(
            SyntheticScan scan, out float area, out int spawns, out double through)
        {
            ArWorldGeometry world = scan.BuildWorld();
            ConformanceGrazingTests.RaysThroughTheSideWalls(scan, world, out double left, out double right);
            var points = new List<Vector3>();
            world.FindSpawnPoints(new SpawnQuery(scan.Player, 3f, 12f, 0.5f, true, 256), points);
            area = world.PlayableArea / scan.Fake.PlayableArea;
            spawns = points.Count;
            through = Math.Max(left, right);
        }

        static void Report(string label, float[] areas, int[] spawns, double[] through)
        {
            float meanArea = 0f;
            for (int n = 0; n < areas.Length; n++)
            {
                meanArea += areas[n] / areas.Length;
            }

            Console.WriteLine(
                $"{label} : surface jouable min {Min(areas):F3}, moyenne {meanArea:F3} ; points d'apparition min {Min(spawns)} ; rayons à travers un mur max {Max(through):P2}");
            Console.WriteLine($"    surfaces {string.Join(" ", Array.ConvertAll(areas, a => a.ToString("F2")))} ; points {string.Join(" ", spawns)}");
        }

        static float Min(float[] values)
        {
            float min = float.MaxValue;
            foreach (float value in values)
            {
                min = MathF.Min(min, value);
            }

            return min;
        }

        static int Min(int[] values)
        {
            int min = int.MaxValue;
            foreach (int value in values)
            {
                min = Math.Min(min, value);
            }

            return min;
        }

        static double Max(double[] values)
        {
            double max = 0;
            foreach (double value in values)
            {
                max = Math.Max(max, value);
            }

            return max;
        }

        // Mesuré sur dix décalages (surface jouable par rapport à la référence, minimum et
        // moyenne ; points d'apparition, minimum ; rayons à travers un mur latéral, maximum).
        // Avant le tri du bruit devant les faces (SettleNoisyHits) et la marge d'arrêt d'un
        // voxel depuis le plan de la surface, puis maintenant :
        //   σ = 0,5 cm : 0,996 / 1,007, 20 pts, 0,36 %  ->  1,000 / 1,016, 20 pts, 0,24 %
        //   σ = 1 cm   : 0,733 / 0,965,  0 pt, 0,18 %  ->  0,904 / 0,998, 11 pts, 0,06 %
        //   σ = 2 cm   : 0,654 / 0,925,  0 pt, 0,06 %  ->  0,842 / 0,977,  5 pts, 0,06 %
        // Le pire cas est le couloir aligné (décalage 0) : ses murs sont posés sur une limite
        // de voxel et la queue du bruit remplit encore, parfois, le voxel libre devant eux. À
        // σ = 2 cm, huit décalages sur dix gardent leurs 20 points d'apparition. Une surface
        // au-dessus de 1 vient des cases que le mur n'entame que d'un ou deux centimètres : la
        // référence les bloque, la grille non (même tolérance que la conformité de la
        // navigation). Essayé sans retenir : enfoncer la mesure de 3 ou 4 cm au lieu de 2 fait
        // échouer 4 puis 13 autres tests (fantômes des pixels mixtes, passant à 15 Hz, mur
        // rasant, conformité du couloir décalé). Risque à confirmer sur appareil : au-delà d'un
        // centimètre de bruit réel, un mur posé sur une limite de voxel peut s'épaissir d'un
        // voxel par endroits.
        // À σ = 2 cm, les chiffres ci-dessus valent pour une seule graine du bruit (20261201).
        // Sur cinq graines (20261201, 1, 7, 12345, 987654321), au pire : surface jouable min
        // 0,833 (graine 1), moyenne 0,976, 5 points d'apparition, 7 décalages sur 10 qui gardent
        // leurs 20 points (graines 1 et 12345), 0,06 % de rayons à travers un mur. Les seuils
        // de σ = 2 cm sont ceux qui tiennent pour les cinq : la surface minimale passe de 0,84 à
        // 0,83 et les décalages complets de 8 à 7, parce que la graine d'origine n'était pas le
        // pire cas, pas parce que le code a changé.
        [TestCase(0.005f, 0.99f, 1.0f, 20, 10, 0.005, Seed)]
        [TestCase(0.01f, 0.9f, 0.99f, 11, 9, 0.005, Seed)]
        [TestCase(0.02f, 0.83f, 0.97f, 5, 7, 0.005, Seed)]
        [TestCase(0.02f, 0.83f, 0.97f, 5, 7, 0.005, 1u)]
        [TestCase(0.02f, 0.83f, 0.97f, 5, 7, 0.005, 7u)]
        [TestCase(0.02f, 0.83f, 0.97f, 5, 7, 0.005, 12345u)]
        [TestCase(0.02f, 0.83f, 0.97f, 5, 7, 0.005, 987654321u)]
        public void GaussianDepthNoiseThickensTheCorridorWallsOnlyThatMuch(
            float sigma, float minArea, float minMeanArea, int minSpawns, int shiftsWithAllSpawns, double maxThrough, uint seed)
        {
            var areas = new float[Shifts];
            var spawns = new int[Shifts];
            var through = new double[Shifts];
            float meanArea = 0f;
            int complete = 0;
            for (int n = 0; n < Shifts; n++)
            {
                SyntheticScan scan = SyntheticScan.Corridor(Shift(n));
                scan.GaussianNoise = sigma;
                scan.NoiseSeed = seed;
                scan.ScanEverywhere();
                Measure(scan, out areas[n], out spawns[n], out through[n]);
                meanArea += areas[n] / Shifts;
                complete += spawns[n] >= 20 ? 1 : 0;
            }

            Report($"couloir, bruit gaussien σ = {sigma * 100f:F1} cm, graine {seed}, {Shifts} décalages, {complete} complets", areas, spawns, through);
            Assert.GreaterOrEqual(Min(areas), minArea, "surface jouable, pire décalage");
            Assert.GreaterOrEqual(meanArea, minMeanArea, "surface jouable moyenne");
            Assert.GreaterOrEqual(Min(spawns), minSpawns, "points d'apparition, pire décalage");
            Assert.GreaterOrEqual(complete, shiftsWithAllSpawns, "décalages qui gardent 20 points d'apparition");
            Assert.LessOrEqual(Max(through), maxThrough, "rayons à travers un mur");
        }

        // Mesuré, rayons à travers un mur latéral avec le second motif (pas de 1,1 m, 10 caps,
        // 4 inclinaisons, 560 images) : couloir aligné 0,00 % ; couloir décalé 3,16 % avant le
        // traitement des pixels mixtes et du bruit, 1,93 % maintenant (premier motif : 0,00 %).
        // Surface jouable 1,000 et 20 ou 21 points d'apparition dans les deux cas. Les trous
        // restants sont presque tous dans le dernier mètre du mur de gauche (z de 3 à 4 m), à
        // toutes les hauteurs : vu de près au premier arrêt, il est ensuite vidé par les rayons
        // des arrêts lointains qui le longent pour toucher le coin du mur du fond, et dont la
        // marge d'arrêt se compte depuis ce mur-là. Objectif (niveau du premier motif) non
        // atteint : le seuil fixe la mesure.
        [TestCase(false, 0.005)]
        [TestCase(true, 0.02)]
        public void OtherScanPatternKeepsTheCorridorWallsAlmostWhole(bool shifted, double maxThrough)
        {
            SyntheticScan scan = SyntheticScan.Corridor(
                shifted ? SyntheticScan.OffLattice : Vector3.Zero, shifted ? ConformanceRoom.ShiftedFloor : 0f);
            scan.ScanEverywhere(1.1f, true, 10, SyntheticScan.OtherPitches);
            Measure(scan, out float area, out int spawns, out double through);
            Console.WriteLine($"couloir décalé={shifted}, second motif de scan ({scan.Images} images) : rayons à travers un mur {through:P2}, surface jouable {area:F3}, {spawns} points d'apparition");
            Assert.LessOrEqual(through, maxThrough, "rayons à travers un mur");
            Assert.That(area, Is.InRange(0.95f, 1.05f), "surface jouable");
            Assert.GreaterOrEqual(spawns, 20, "points d'apparition");
        }
    }
}
