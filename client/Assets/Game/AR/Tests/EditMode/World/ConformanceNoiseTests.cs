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
    /// Le couloir scanné sous un bruit de profondeur gaussien, et avec un second motif de scan.
    /// Un bruit gaussien n'est pas borné : une mesure sur vingt s'écarte de plus de deux écarts
    /// types, et un voxel libre devant un mur se remplit dès que trois mesures y tombent. Dix
    /// positions du couloir par rapport à la grille de voxels (décalé de 0 à 9 cm en X, de 0 à
    /// 6,3 cm en Z) : le résultat dépend de la distance des faces aux limites de voxel. Les
    /// seuils sont les valeurs mesurées, sans marge de confort.
    /// </summary>
    public sealed class ConformanceNoiseTests
    {
        const int Offsets = 10;

        static SyntheticScan Corridor(int offset, IntegrationRule rule)
        {
            return SyntheticScan.Corridor(
                new Vector3(offset * 0.01f, 0f, offset * 0.007f), 0f, new OccupancySettings { Rule = rule });
        }

        static void Measure(SyntheticScan scan, out float area, out int spawns, out double throughWalls)
        {
            ArWorldGeometry world = scan.BuildWorld();
            ConformanceGrazingTests.RaysThroughTheSideWalls(scan, world, out double left, out double right);
            var points = new List<Vector3>();
            world.FindSpawnPoints(new SpawnQuery(scan.Player, 3f, 12f, 0.5f, true, 256), points);
            area = world.PlayableArea / scan.Fake.PlayableArea;
            spawns = points.Count;
            throughWalls = Math.Max(left, right);
        }

        // Mesuré sur dix décalages : surface jouable moyenne et pire (AR / référence), nombre de
        // décalages sans aucun point d'apparition (3 à 12 m, à 50 cm des murs), pire part de
        // rayons à travers un mur latéral.
        //   0,5 cm : 1,016  1,000  0  0,06 %     (avant ce lot : 1,006  0,992  0  0,18 %)
        //   1 cm   : 0,983  0,796  1  0,06 %     (avant : 0,961  0,717  1)
        //   2 cm   : 0,935  0,671  2  0,00 %     (avant : 0,918  0,654  2)
        //   à la lettre, 1 cm : 1,008  0,892  0  56,8 %
        // Le pire cas est toujours le couloir aligné (décalage 0) : ses murs sont posés sur des
        // limites de voxel, et la queue du bruit remplit le voxel libre devant eux. À 1 cm de
        // bruit il perd 20 % de sa surface et tous ses points d'apparition ; à 1 cm de décalage
        // il en garde 16 sur 20 (4 avant ce lot). Les seuils sont ces valeurs, à une marge près
        // pour les écarts d'arrondi entre .NET et Unity : ce n'est pas un niveau jugé
        // acceptable, c'est l'état mesuré. À confronter au bruit réel sur appareil.
        [TestCase(IntegrationRule.SurfaceAware, 0.005f, 1.00f, 0.98f, 0, 0.005)]
        [TestCase(IntegrationRule.SurfaceAware, 0.01f, 0.97f, 0.77f, 1, 0.005)]
        [TestCase(IntegrationRule.SurfaceAware, 0.02f, 0.92f, 0.65f, 2, 0.005)]
        [TestCase(IntegrationRule.Literal, 0.01f, 0.99f, 0.87f, 0, 1.0)]
        public void CorridorUnderGaussianNoise(
            IntegrationRule rule, float sigma, float minMeanArea, float minWorstArea, int maxWithoutSpawn, double maxThroughWalls)
        {
            float worstArea = float.PositiveInfinity;
            float areaSum = 0f;
            int fewestSpawns = int.MaxValue;
            int withoutSpawn = 0;
            double worstThrough = 0.0;
            string detail = "";
            for (int offset = 0; offset < Offsets; offset++)
            {
                SyntheticScan scan = Corridor(offset, rule);
                scan.GaussianNoise = sigma;
                scan.ScanEverywhere();
                Measure(scan, out float area, out int spawns, out double through);
                worstArea = MathF.Min(worstArea, area);
                areaSum += area;
                fewestSpawns = Math.Min(fewestSpawns, spawns);
                withoutSpawn += spawns == 0 ? 1 : 0;
                worstThrough = Math.Max(worstThrough, through);
                detail += $" {area:F2}/{spawns}";
            }

            float meanArea = areaSum / Offsets;

            Console.WriteLine($"bruit gaussien {sigma * 100f:F1} cm, {rule} : surface jouable moyenne {meanArea:F3}, pire {worstArea:F3} ; points d'apparition au pire {fewestSpawns}, {withoutSpawn} décalage(s) sans aucun ; rayons à travers un mur au pire {worstThrough:P2} ; par décalage (surface/points) :{detail}");
            Assert.GreaterOrEqual(meanArea, minMeanArea, "surface jouable moyenne");
            Assert.GreaterOrEqual(worstArea, minWorstArea, "pire surface jouable");
            Assert.LessOrEqual(withoutSpawn, maxWithoutSpawn, "décalages sans point d'apparition");
            Assert.LessOrEqual(worstThrough, maxThroughWalls, "rayons à travers un mur");
            if (rule == IntegrationRule.Literal)
            {
                // Témoin : la lecture littérale n'épaissit pas les murs, elle les troue.
                Assert.GreaterOrEqual(worstThrough, 0.4);
            }
        }

        // Mesuré avec le second motif (un arrêt tous les 1,1 m, dix caps, quatre inclinaisons,
        // 560 images) : aucun rayon à travers les murs du couloir aligné, 1,46 % à travers le
        // mur de gauche du couloir décalé (2,22 % avant ce lot ; 0,00 % avec le premier motif).
        // Ce mur ne mord que de 3 cm sur ses voxels : les rayons qui vont toucher le sol, le
        // plafond ou le mur du fond en passant par leur partie libre les vident dans les images
        // où ils ne reçoivent pas de mesure. La marge comptée depuis le plan ne protège que des
        // rayons qui touchent ce même mur. Le seuil est la valeur mesurée, pas un objectif.
        [TestCase(false, 0.0)]
        [TestCase(true, 0.02)]
        public void CorridorScannedWithTheSecondPattern(bool shifted, double maxThroughWalls)
        {
            SyntheticScan scan = SyntheticScan.Corridor(
                shifted ? SyntheticScan.OffLattice : Vector3.Zero, shifted ? ConformanceRoom.ShiftedFloor : 0f);
            scan.ScanEverywhere(1.1f, true, 10, SyntheticScan.SecondPitches);
            Measure(scan, out float area, out int spawns, out double through);
            Console.WriteLine($"second motif, couloir décalé={shifted} : {scan.Images} images, rayons à travers un mur {through:P2}, surface jouable {area:F3}, {spawns} points d'apparition");
            Assert.LessOrEqual(through, maxThroughWalls, "rayons à travers un mur");
            Assert.That(area, Is.InRange(0.98f, 1.02f), "surface jouable");
            Assert.GreaterOrEqual(spawns, 20);
        }
    }
}
