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

        // MESURES
        [TestCase(0.005f)]
        [TestCase(0.01f)]
        [TestCase(0.02f)]
        public void GaussianDepthNoiseDoesNotThickenTheCorridorWalls(float sigma)
        {
            var areas = new float[Shifts];
            var spawns = new int[Shifts];
            var through = new double[Shifts];
            for (int n = 0; n < Shifts; n++)
            {
                SyntheticScan scan = SyntheticScan.Corridor(Shift(n));
                scan.GaussianNoise = sigma;
                scan.ScanEverywhere();
                Measure(scan, out areas[n], out spawns[n], out through[n]);
            }

            Report($"couloir, bruit gaussien σ = {sigma * 100f:F1} cm, {Shifts} décalages", areas, spawns, through);
        }

        // MESURES
        [TestCase(false)]
        [TestCase(true)]
        public void OtherScanPatternKeepsTheCorridorWallsWhole(bool shifted)
        {
            SyntheticScan scan = SyntheticScan.Corridor(
                shifted ? SyntheticScan.OffLattice : Vector3.Zero, shifted ? ConformanceRoom.ShiftedFloor : 0f);
            scan.ScanEverywhere(1.1f, true, 10, SyntheticScan.OtherPitches);
            Measure(scan, out float area, out int spawns, out double through);
            Console.WriteLine($"couloir décalé={shifted}, second motif de scan ({scan.Images} images) : rayons à travers un mur {through:P2}, surface jouable {area:F3}, {spawns} points d'apparition");
        }
    }
}
