using System;
using System.Numerics;
using Game.AR.Occupancy;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Choix du voisin et pixels mixtes de la règle <see cref="IntegrationRule.SurfaceAware"/>,
    /// sur des images écrites à la main : caméra à l'origine, regard vers +Z, un échantillon
    /// par pixel. Une colonne d'échantillons de profondeur d voit x = (u + 0,5 - 40) / 60 × d.
    /// </summary>
    public sealed class OccupancySurfaceTests
    {
        const int Columns = 80;
        const int Rows = 60;
        const float Focal = 60f;

        /// <summary>Image dont chaque colonne a une seule profondeur.</summary>
        static DepthFrame Frame(Func<int, float> depthOfColumn)
        {
            return Frame((u, v) => depthOfColumn(u));
        }

        static DepthFrame Frame(Func<int, int, float> depthOfPixel)
        {
            var depth = new float[Columns * Rows];
            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    depth[(v * Columns) + u] = depthOfPixel(u, v);
                }
            }

            return new DepthFrame(depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, new Pose(Vector3.Zero, Quaternion.Identity));
        }

        static OccupancyGrid Integrate(IntegrationRule rule, Func<int, float> depthOfColumn)
        {
            var grid = new OccupancyGrid(new OccupancySettings { Rule = rule });
            grid.Integrate(Frame(depthOfColumn));
            return grid;
        }

        [Test]
        public void SampleAtTheEdgeOfAnObjectTakesItsNeighbourOnTheObject()
        {
            // Objet de face à 1,995 m sur la moitié gauche de l'image, fond à 4 m. Sa face est
            // 5 mm avant la limite de voxel z = 2 : enfoncée de 2 cm le long de sa normale, la
            // mesure tombe dans le voxel 20 ; sans cela, ou enfoncée de côté, dans le voxel 19.
            // Les deux colonnes du bord (38 et 39) ont leur voisin de droite sur le fond : seul
            // le voisin de gauche, sur l'objet, donne la bonne normale.
            OccupancyGrid grid = Integrate(IntegrationRule.SurfaceAware, u => u < 40 ? 1.995f : 4f);
            var edgeFront = new Vector3(-0.03f, -0.02f, 1.95f);
            var edgeInside = new Vector3(-0.03f, -0.02f, 2.05f);
            Assert.Greater(grid.GetCount(edgeInside), 0, "le bord de l'objet est dans le voxel de sa matière");
            Assert.AreEqual(0, grid.GetCount(edgeFront), "rien devant la face, même au bord");

            // Loin du bord, les deux voisins sont sur l'objet : même résultat.
            Assert.Greater(grid.GetCount(new Vector3(-0.55f, -0.02f, 2.05f)), 0);
            Assert.AreEqual(0, grid.GetCount(new Vector3(-0.55f, -0.02f, 1.95f)));

            // Les autres règles n'enfoncent rien : la mesure reste devant la limite.
            OccupancyGrid plain = Integrate(IntegrationRule.HitProtects, u => u < 40 ? 1.995f : 4f);
            Assert.Greater(plain.GetCount(edgeFront), 0);
            Assert.AreEqual(0, plain.GetCount(edgeInside));
        }

        [Test]
        public void MixedPixelBetweenAnObjectAndTheBackgroundFillsNothingButStillCarves()
        {
            // Colonne 40 entre l'objet (2 m, à gauche) et le fond (4 m, à droite), à une
            // profondeur qui change d'une ligne à l'autre (3,03 m sur les lignes 29 et 30, 2,4 ou
            // 3,6 m ailleurs) : un saut de chaque côté, aucun plan dans aucune direction.
            Func<int, int, float> scene = (u, v) => u < 40 ? 2f : u > 40 ? 4f : v == 29 || v == 30 ? 3.03f : v % 2 == 0 ? 2.4f : 3.6f;
            var ghost = new Vector3(0.025f, -0.02f, 3.05f);
            var mixed = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.SurfaceAware });
            mixed.Integrate(Frame(scene));
            Assert.AreEqual(0, mixed.GetCount(ghost), "aucun voxel touché par un pixel mixte");
            var plain = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.HitProtects });
            plain.Integrate(Frame(scene));
            Assert.Greater(plain.GetCount(ghost), 0, "les autres règles le remplissent");

            // Son rayon vide quand même ce qu'il traverse.
            var grid = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.SurfaceAware });
            var onTheWay = new Vector3(0.021f, -0.02f, 2.55f);
            for (int n = 0; n < 8; n++)
            {
                grid.MarkHit(onTheWay);
            }

            grid.Commit(Vector3.Zero);
            Assert.AreEqual(8, grid.GetCount(onTheWay));
            grid.Integrate(Frame(scene));
            Assert.Less(grid.GetCount(onTheWay), 8);
        }

        [Test]
        public void ThinPoleInFrontOfTheBackgroundIsStillFilled()
        {
            // Une seule colonne à 2,03 m devant le fond : un saut de chaque côté, comme un pixel
            // mixte, mais la colonne se prolonge de haut en bas sur un même plan.
            OccupancyGrid grid = Integrate(IntegrationRule.SurfaceAware, u => u == 40 ? 2.03f : 4f);
            int hits = grid.GetCount(new Vector3(0.02f, -0.02f, 2.05f)) + grid.GetCount(new Vector3(-0.02f, -0.02f, 2.05f));
            Assert.Greater(hits, 0, "le poteau est mesuré");

            // Sa mesure ne protège pas le vide devant lui : la marge d'arrêt reste de 15 cm.
            var before = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.SurfaceAware });
            var inFront = new Vector3(0.012f, -0.02f, 1.55f);
            for (int n = 0; n < 8; n++)
            {
                before.MarkHit(inFront);
            }

            before.Commit(Vector3.Zero);
            // Fond mesuré à gauche seulement : seuls les rayons du poteau traversent ce voxel.
            before.Integrate(Frame(u => u == 40 ? 2.03f : u == 38 || u == 36 ? 4f : 0f));
            Assert.Less(before.GetCount(inFront), 8, "le rayon du poteau vide l'espace devant lui");
        }

        [Test]
        public void GrazingWallIsOneSurfaceAndIsNotTakenForMixedPixels()
        {
            // Mur vu à 80° d'incidence : la profondeur varie de plusieurs décimètres d'une
            // colonne à l'autre, mais son inverse varie linéairement. Plan x = 0,5 + z / tan(80°)…
            // soit, pour le rayon de pente s = x / z : z = 0,5 / (s - 0,1763).
            Func<int, float> wall = u =>
            {
                float slope = (u + 0.5f - 40f) / Focal;
                return slope > 0.26f ? 0.5f / (slope - 0.1763f) : 0f;
            };
            OccupancyGrid grid = Integrate(IntegrationRule.SurfaceAware, wall);
            int measured = 0;
            int filled = 0;
            for (int u = 0; u < Columns; u++)
            {
                float d = wall(u);
                if (d < 0.5f || d > 7.5f)
                {
                    continue;
                }

                // Le point mesuré, enfoncé de 2 cm dans le mur (normale : +X pour l'essentiel).
                float x = (u + 0.5f - 40f) / Focal * d;
                measured++;
                filled += grid.GetCount(new Vector3(x + 0.02f, -0.02f, d)) > 0 ? 1 : 0;
            }

            Assert.Greater(measured, 15);
            Assert.AreEqual(measured, filled, "chaque colonne du mur rasant remplit son voxel");
        }

        /// <summary>Somme des compteurs de la couche de voxels 19 (z de 1,9 à 2 m), devant un
        /// mur mesuré à 2,03 m, au centre de l'image.</summary>
        static int InFrontOfTheWall(OccupancyGrid grid)
        {
            int sum = 0;
            for (float x = -0.15f; x < 0.2f; x += 0.1f)
            {
                sum += grid.GetCount(new Vector3(x, -0.05f, 1.95f)) + grid.GetCount(new Vector3(x, 0.05f, 1.95f));
            }

            return sum;
        }

        [Test]
        public void NoisyMeasuresInFrontOfAWallAreCountedInTheWall()
        {
            // Mur de face à 2,03 m ; un échantillon sur 36 tombe 7 cm devant, dans la couche de
            // voxels précédente. Le voxel du mur, un voxel plus loin le long de la normale,
            // reçoit bien plus de quatre fois plus de mesures : c'est du bruit du même mur.
            Func<int, int, float> scene = (u, v) => u % 6 == 3 && v % 6 == 3 ? 1.96f : 2.03f;
            var grid = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.SurfaceAware });
            grid.Integrate(Frame(scene));
            Assert.AreEqual(0, InFrontOfTheWall(grid), "rien devant le mur");
            Assert.Greater(grid.GetCount(new Vector3(0.05f, 0.05f, 2.05f)), 0);

            var plain = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.HitProtects });
            plain.Integrate(Frame(scene));
            Assert.Greater(InFrontOfTheWall(plain), 0, "les autres règles remplissent le voxel de devant");
        }

        [Test]
        public void SurfaceThresholdsComeFromTheSettings()
        {
            // Mêmes scènes que ci-dessus : chaque seuil, poussé à l'extrême, défait la correction
            // qu'il règle.
            Func<int, int, float> noisy = (u, v) => u % 6 == 3 && v % 6 == 3 ? 1.96f : 2.03f;
            var neverOutnumbered = new OccupancyGrid(new OccupancySettings { NoisyHitRatio = 65536 });
            neverOutnumbered.Integrate(Frame(noisy));
            Assert.Greater(InFrontOfTheWall(neverOutnumbered), 0, "NoisyHitRatio");

            // Pixel mixte de la colonne 40, entre un objet et un fond vus un peu de biais (1 cm de
            // profondeur par colonne) : le rapport de saut a un écart entre voisins à dépasser.
            Func<int, int, float> mixedScene = (u, v) => u < 40 ? 2f + (0.01f * (40 - u)) : u > 40 ? 4f + (0.01f * (u - 40))
                : v == 29 || v == 30 ? 3.03f : v % 2 == 0 ? 2.4f : 3.6f;
            var ghost = new Vector3(0.025f, -0.02f, 3.05f);
            var reference = new OccupancyGrid();
            reference.Integrate(Frame(mixedScene));
            Assert.AreEqual(0, reference.GetCount(ghost), "réglages par défaut : pixel mixte");
            foreach (OccupancySettings settings in new[]
            {
                new OccupancySettings { MinJumpInVoxels = 30f },
                new OccupancySettings { JumpRatio = 1000f },
                new OccupancySettings { SameSurfaceTolerance = 3f },
            })
            {
                var grid = new OccupancyGrid(settings);
                grid.Integrate(Frame(mixedScene));
                Assert.Greater(grid.GetCount(ghost), 0, $"saut {settings.MinJumpInVoxels} voxel, rapport {settings.JumpRatio}, tolérance {settings.SameSurfaceTolerance} m : plus de pixel mixte");
            }
        }

        [Test]
        public void MinorityInFrontOfAFullVoxelIsCountedInItButNotInFrontOfAnUnknownOne()
        {
            // Une colonne d'échantillons sur trois à 1,97 m, les deux autres à 2,03 m : le voxel
            // de devant reçoit moitié moins de mesures que celui du mur, pas quatre fois moins.
            Func<int, float> scene = u => u % 3 == 2 ? 1.97f : 2.03f;
            OccupancyGrid unknown = Integrate(IntegrationRule.SurfaceAware, scene);
            Assert.Greater(InFrontOfTheWall(unknown), 0, "mur inconnu : les deux couches se remplissent");

            // Même image devant un mur déjà plein : la minorité est comptée dans le mur.
            var known = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.SurfaceAware });
            for (float x = -0.45f; x < 0.5f; x += 0.1f)
            {
                for (float y = -0.45f; y < 0.5f; y += 0.1f)
                {
                    for (int n = 0; n < 3; n++)
                    {
                        known.MarkHit(new Vector3(x, y, 2.05f));
                    }
                }
            }

            known.Commit(Vector3.Zero);
            known.Integrate(Frame(scene));
            Assert.AreEqual(0, InFrontOfTheWall(known), "rien devant un mur connu");
        }
    }
}
