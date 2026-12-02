using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Mise à jour plan par plan du niveau C comparée, voxel par voxel, au calcul complet (issue
    /// #16, relecture de #496 et #497) : une mise à jour complète donne exactement la grille d'un
    /// calcul complet ; une mise à jour incomplète ne retire rien et n'ajoute rien hors de
    /// « ancien ∪ attendu ». Les blocs vidés puis remplis à nouveau visent les caches de bloc de
    /// <see cref="PlaneVolumes"/> et de <see cref="OccupancyGrid"/>.
    /// </summary>
    public sealed class PlaneVolumesDifferentialTests
    {
        static readonly Vector3 Camera = new Vector3(0f, 1.6f, 0f);
        static readonly long[] Budgets = { 0, 1, 2_000, 15_000, 50_000 };

        static HashSet<(int, int, int)> Full(OccupancySnapshot snapshot)
        {
            var voxels = new HashSet<(int, int, int)>();
            var found = new List<VoxelIndex>();
            snapshot.CopyFullVoxels(-20f, 20f, found);
            foreach (VoxelIndex v in found)
            {
                voxels.Add((v.X, v.Y, v.Z));
            }

            return voxels;
        }

        /// <summary>Grille d'un calcul complet : tous les plans voxélisés d'un coup.</summary>
        static HashSet<(int, int, int)> Expected(List<VerticalPlane> vertical, List<HorizontalPlane> horizontal)
        {
            var points = new List<Vector3>();
            new PlaneVoxelizer().Voxelize(vertical, horizontal, Camera, points, out _);
            var grid = new OccupancyGrid();
            grid.ReplaceAll(points);
            grid.Publish();
            return Full(grid.Snapshot);
        }

        static void AssertSame(HashSet<(int, int, int)> expected, HashSet<(int, int, int)> actual, string step)
        {
            var missing = new HashSet<(int, int, int)>(expected);
            missing.ExceptWith(actual);
            var extra = new HashSet<(int, int, int)>(actual);
            extra.ExceptWith(expected);
            Assert.IsTrue(missing.Count == 0 && extra.Count == 0, $"{step} : {missing.Count} voxel(s) manquant(s), {extra.Count} en trop");
        }

        /// <summary>Mur de <paramref name="a"/> à <paramref name="b"/>, vu du côté de la caméra.</summary>
        static VerticalPlane Wall(Vector2 a, Vector2 b, float bottom, float top)
        {
            Vector2 along = b - a;
            var normal = new Vector3(-along.Y, 0f, along.X);
            Vector2 middle = 0.5f * (a + b);
            if ((normal.X * (Camera.X - middle.X)) + (normal.Z * (Camera.Z - middle.Y)) < 0f)
            {
                normal = -normal;
            }

            return VerticalPlane.Rectangle(new Vector3(a.X, 0f, a.Y), new Vector3(b.X, 0f, b.Y), bottom, top, normal);
        }

        [Test]
        public void ABlockEmptiedByARemovedPlaneIsFilledAgainByTheNextPlane()
        {
            // Bloc (0, 0, 0) de la grille : x, y, z de 0 à 1,6 m. Le mur A le remplit seul ; il
            // disparaît, puis B arrive dans le même bloc et C, B décalé d'un bloc, dans le voisin
            // (mêmes indices locaux).
            VerticalPlane a = VerticalPlane.Rectangle(new Vector3(0.3f, 0f, 0.5f), new Vector3(1f, 0f, 0.5f), 0.2f, 0.8f, -Vector3.UnitZ);
            VerticalPlane b = VerticalPlane.Rectangle(new Vector3(0.2f, 0f, 1f), new Vector3(1.2f, 0f, 1f), 0.1f, 1.2f, -Vector3.UnitZ);
            VerticalPlane c = VerticalPlane.Rectangle(new Vector3(1.8f, 0f, 1f), new Vector3(2.8f, 0f, 1f), 0.1f, 1.2f, -Vector3.UnitZ);
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            var none = new List<HorizontalPlane>();
            var steps = new[]
            {
                new List<VerticalPlane> { a },
                new List<VerticalPlane>(),
                new List<VerticalPlane> { b, c },
                new List<VerticalPlane> { c },
                new List<VerticalPlane> { a, c },
            };
            for (int n = 0; n < steps.Length; n++)
            {
                volumes.Update(steps[n], none, Camera, grid, out _);
                grid.Publish();
                Assert.IsTrue(volumes.Complete);
                HashSet<(int, int, int)> expected = Expected(steps[n], none);
                AssertSame(expected, Full(grid.Snapshot), $"étape {n}");
                Assert.AreEqual(expected.Count, volumes.VoxelCount, $"étape {n} : voxels comptés");
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void RandomEditsMatchTheFullComputationVoxelByVoxel(int seed)
        {
            var random = new Random(seed);
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane>();
            float floor = 0f;
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            HashSet<(int, int, int)> before = new HashSet<(int, int, int)>();
            int complete = 0, incomplete = 0, forced = 0, run = 0, hold = 0;
            Vector3? respawn = null;
            for (int step = 0; step < 400; step++)
            {
                if (hold > 0)
                {
                    hold--;
                }
                else if (random.Next(4) == 0)
                {
                    volumes.OperationBudget = Budgets[random.Next(Budgets.Length)];
                }

                if (respawn is Vector3 near)
                {
                    // Un petit mur arrive là où un autre vient de disparaître : souvent le même
                    // bloc, vidé à la mise à jour précédente, rempli en premier à celle-ci.
                    var start = new Vector2(near.X + 0.1f, near.Z);
                    vertical.Add(Wall(start, start + new Vector2(0.4f, 0.2f), 0.1f, near.Y + 0.6f));
                    respawn = null;
                }
                else if (vertical.Count > 0 && random.Next(4) == 0)
                {
                    int gone = random.Next(vertical.Count);
                    respawn = vertical[gone].Boundary[0];
                    vertical.RemoveAt(gone);
                }

                if (step % 100 == 50)
                {
                    // Tous les contours dans de nouveaux tableaux, dix murs de plus, un plan par
                    // mise à jour : la 9ᵉ mise à jour est forcée.
                    for (int n = 0; n < vertical.Count; n++)
                    {
                        vertical[n] = VerticalPlane.FromBoundary(vertical[n].Normal, (Vector3[])vertical[n].Boundary.Clone());
                    }

                    for (int n = 0; n < 10; n++)
                    {
                        var start = new Vector2(-5f + n, 5f);
                        vertical.Add(Wall(start, start + new Vector2(0.8f, 0f), 0f, 2f));
                    }

                    volumes.OperationBudget = 1;
                    hold = 10;
                }
                else
                {
                    int edits = random.Next(4);
                    for (int e = 0; e < edits; e++)
                    {
                        Edit(random, vertical, horizontal, ref floor);
                    }
                }

                bool limited = volumes.OperationBudget > 0 && run < PlaneVolumes.MaxIncompleteUpdates;
                volumes.Update(vertical, horizontal, Camera, grid, out _);
                grid.Publish();
                HashSet<(int, int, int)> actual = Full(grid.Snapshot);
                HashSet<(int, int, int)> expected = Expected(vertical, horizontal);
                string where = $"graine {seed}, étape {step}, budget {volumes.OperationBudget}";
                if (volumes.Complete)
                {
                    AssertSame(expected, actual, where);
                    Assert.AreEqual(expected.Count, volumes.VoxelCount, $"{where} : voxels comptés");
                    complete++;
                    forced += limited ? 0 : (volumes.OperationBudget > 0 ? 1 : 0);
                    run = 0;
                }
                else
                {
                    Assert.IsTrue(limited, $"{where} : seule une mise à jour à budget peut rester incomplète");
                    Assert.IsTrue(before.IsSubsetOf(actual), $"{where} : une mise à jour incomplète ne retire rien");
                    var allowed = new HashSet<(int, int, int)>(before);
                    allowed.UnionWith(expected);
                    Assert.IsTrue(actual.IsSubsetOf(allowed), $"{where} : rien hors de « ancien ∪ attendu »");
                    incomplete++;
                    run++;
                }

                before = actual;
            }

            Assert.Greater(complete, 100, "des mises à jour complètes");
            Assert.Greater(incomplete, 20, "des mises à jour incomplètes");
            Assert.Greater(forced, 0, "au moins une mise à jour forcée");
        }

        /// <summary>Une retouche au hasard de la liste des plans, comme les feraient les
        /// détections successives d'AR Foundation.</summary>
        static void Edit(Random random, List<VerticalPlane> vertical, List<HorizontalPlane> horizontal, ref float floor)
        {
            float R(float min, float max) => min + ((float)random.NextDouble() * (max - min));
            Vector2 Point() => new Vector2(R(-6f, 6f), R(-6f, 6f));
            int i = vertical.Count > 0 ? random.Next(vertical.Count) : -1;
            switch (random.Next(11))
            {
                case 0:
                case 1:
                    // Ajout : petit mur (un ou deux blocs de 1,6 m), le plus souvent près de
                    // l'origine pour vider et remplir les mêmes blocs, ou grand.
                    Vector2 start = random.Next(3) == 0 ? Point() : new Vector2(R(-2f, 2f), R(-2f, 2f));
                    float length = random.Next(4) == 0 ? R(2f, 6f) : R(0.2f, 1f);
                    float angle = random.Next(2) == 0 ? 0.5f * MathF.PI * random.Next(4) : R(0f, 2f * MathF.PI);
                    vertical.Add(Wall(start, start + (length * new Vector2(MathF.Cos(angle), MathF.Sin(angle))), R(0f, 0.5f), R(0.8f, 2.5f)));
                    break;
                case 2 when i >= 0:
                    // Agrandissement : nouveau contour, plus long et plus haut.
                    Vector3[] grown = vertical[i].Boundary;
                    var a = new Vector2(grown[0].X, grown[0].Z);
                    var b = new Vector2(grown[1].X, grown[1].Z);
                    vertical[i] = Wall(a, b + (R(0.1f, 1f) * Vector2.Normalize(b - a)), grown[0].Y, grown[2].Y + R(0f, 0.3f));
                    break;
                case 3 when vertical.Count >= 2:
                    // Fusion : deux plans remplacés par un seul qui va de l'un à l'autre.
                    int j = (i + 1 + random.Next(vertical.Count - 1)) % vertical.Count;
                    Vector3 p = vertical[i].Boundary[0];
                    Vector3 q = vertical[j].Boundary[1];
                    if ((new Vector2(p.X, p.Z) - new Vector2(q.X, q.Z)).Length() > 0.1f)
                    {
                        VerticalPlane merged = Wall(new Vector2(p.X, p.Z), new Vector2(q.X, q.Z), 0f, 2.5f);
                        vertical.RemoveAt(Math.Max(i, j));
                        vertical.RemoveAt(Math.Min(i, j));
                        vertical.Add(merged);
                    }

                    break;
                case 4 when i >= 0:
                case 10 when i >= 0:
                    // Disparition.
                    vertical.RemoveAt(i);
                    break;
                case 5 when i >= 0:
                    // Chevauchement : copie décalée de 5 cm, voxels en commun.
                    var shifted = (Vector3[])vertical[i].Boundary.Clone();
                    for (int k = 0; k < shifted.Length; k++)
                    {
                        shifted[k].X += 0.05f;
                    }

                    vertical.Add(VerticalPlane.FromBoundary(vertical[i].Normal, shifted));
                    break;
                case 6 when i >= 0:
                    // Mêmes contours dans un nouveau tableau : recalculé, mêmes voxels.
                    vertical[i] = VerticalPlane.FromBoundary(vertical[i].Normal, (Vector3[])vertical[i].Boundary.Clone());
                    break;
                case 7:
                    // Changement d'ordre des deux listes.
                    Shuffle(random, vertical);
                    Shuffle(random, horizontal);
                    break;
                case 8:
                    // Table ajoutée ou retirée, sol présent ou non.
                    if (horizontal.Count > 1 && random.Next(3) == 0)
                    {
                        horizontal.RemoveAt(1 + random.Next(horizontal.Count - 1));
                    }
                    else if (horizontal.Count == 0)
                    {
                        horizontal.Add(PlaneVolumesTests.Quad(floor, -7f, -7f, 7f, 7f));
                    }
                    else
                    {
                        Vector2 corner = Point();
                        horizontal.Add(PlaneVolumesTests.Quad(floor + R(0.4f, 1f), corner.X, corner.Y, corner.X + R(0.3f, 1.5f), corner.Y + R(0.3f, 1.5f)));
                    }

                    break;
                case 9:
                    // Sol qui change de couche de voxels (tous les volumes posés au sol changent) ou
                    // qui disparaît.
                    floor = floor == 0f ? 0.12f : 0f;
                    for (int k = 0; k < horizontal.Count; k++)
                    {
                        HorizontalPlane h = horizontal[k];
                        bool isFloor = h.MaxX - h.MinX > 10f;
                        if (isFloor && random.Next(4) == 0)
                        {
                            horizontal.RemoveAt(k--);
                        }
                        else
                        {
                            horizontal[k] = PlaneVolumesTests.Quad(isFloor ? floor : h.Height, h.MinX, h.MinZ, h.MaxX, h.MaxZ);
                        }
                    }

                    break;
            }
        }

        static void Shuffle<T>(Random random, List<T> list)
        {
            for (int n = list.Count - 1; n > 0; n--)
            {
                int k = random.Next(n + 1);
                (list[n], list[k]) = (list[k], list[n]);
            }
        }
    }
}
