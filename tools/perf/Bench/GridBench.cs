using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
using Game.Core.Contracts;

namespace Game.Perf
{
    /// <summary>
    /// Grille d'occupation aux trois niveaux (spec, section 4 : « mise à jour de la grille
    /// d'occupation en moins de 4 ms par image, hors du thread principal »).
    /// <list type="bullet">
    /// <item>A : profondeur jusqu'à 8 m, bruit σ = 0,5 cm (hypothèse LiDAR).</item>
    /// <item>B : profondeur coupée à 5 m, bruit σ = 1,5 cm (hypothèse ARCore, comme le banc de
    /// comparaison des niveaux pour la portée).</item>
    /// <item>C : plans détectés (<see cref="PlaneVolumes"/>), sans profondeur.</item>
    /// </list>
    /// Le travail de fond (<c>Integrate</c>, <c>PlaneVolumes.Update</c>) et la publication sur le
    /// thread principal (<c>Publish</c>) sont mesurés séparément, comme les fait
    /// <c>OccupancyGridRunner</c>.
    /// </summary>
    internal static class GridBench
    {
        public static OccupancyGrid Depth(Bench bench, Scene scene, string tier, float range, float sigma, int playFrames)
        {
            string group = $"Grille, niveau {tier} — {scene.Name}";
            OccupancyGrid grid = null;
            uint seed = 20261202u;
            var scan = new List<DepthFrame>();
            foreach (Pose pose in scene.ScanPath())
            {
                scan.Add(scene.Render(pose, range, sigma, ref seed));
            }

            var play = new List<DepthFrame>();
            foreach (Pose pose in scene.PlayPath(playFrames))
            {
                play.Add(scene.Render(pose, range, sigma, ref seed));
            }

            // Scan : chaque passage repart d'une grille vide, image par image, dans l'ordre.
            bench.RunPair(
                group,
                $"scan : intégration d'une image (fond), {scan.Count} images",
                "scan : publication (thread principal)",
                scan.Count,
                i => grid.Integrate(scan[i % scan.Count]),
                k => grid.Publish(),
                warmup: 0,
                note: "80 × 60 échantillons par image",
                reset: k => grid = new OccupancyGrid());

            // Jeu : chaque passage repart de la grille scannée.
            Result[] game = bench.RunPair(
                group,
                "jeu : intégration d'une image (fond)",
                "jeu : publication (thread principal)",
                play.Count,
                i => grid.Integrate(play[i % play.Count]),
                k => grid.Publish(),
                warmup: 0,
                reset: k =>
                {
                    grid = new OccupancyGrid();
                    foreach (DepthFrame frame in scan)
                    {
                        grid.Integrate(frame);
                    }

                    grid.Publish();
                });
            game[0].Note = $"{grid.BlockCount} blocs de 16³ voxels";
            return grid;
        }

        /// <summary>Niveau C. Plans de la scène ; « croissance » : à chaque mise à jour, deux plans
        /// reçoivent un nouveau contour un peu plus grand (ARCore agrandit les plans pendant le
        /// scan, et <c>PlaneSource</c> alloue alors un nouveau tableau de sommets).</summary>
        public static void Planes(Bench bench, Scene scene, int samples)
        {
            string group = $"Grille, niveau C — {scene.Name}";
            var camera = scene.Player;
            var grid = new OccupancyGrid();
            var volumes = new PlaneVolumes(new PlaneVoxelizer());
            var vertical = new List<VerticalPlane>(scene.Vertical);
            var horizontal = new List<HorizontalPlane>(scene.Horizontal);

            // Calcul complet : ce que fait OccupancyGridRunner au changement de source.
            bench.RunPair(
                group,
                "calcul complet (fond) : grille vidée, tous les plans",
                "calcul complet : publication (thread principal)",
                samples,
                k =>
                {
                    grid.ReplaceAll(null);
                    volumes.Clear();
                    volumes.Update(vertical, horizontal, camera, grid, out _);
                },
                k => grid.Publish(),
                note: $"{vertical.Count} plans verticaux, {horizontal.Count} horizontaux");
            volumes.Update(vertical, horizontal, camera, grid, out _);
            grid.Publish();
            long full = Visit(grid, volumes, vertical, horizontal, camera);
            int voxels = volumes.VoxelCount;
            var voxelizer = new PlaneVoxelizer();
            var points = new List<Vector3>();
            Result alone = bench.Run(group, "dont voxélisation seule (PlaneVoxelizer.Voxelize)", samples, k => voxelizer.Voxelize(vertical, horizontal, camera, points, out _));
            alone.Note = $"{points.Count} points pour {voxels} voxels pleins";

            // Ce que fait OccupancyGridRunner : un calcul complet étalé en tâches d'au plus
            // PlanesOperationBudget (50 000) opérations, plus un plan ; un échantillon par tâche.
            var sliced = new PlaneVolumes(new PlaneVoxelizer()) { OperationBudget = 50_000 };
            var slicedGrid = new OccupancyGrid();
            int tasks = 0;
            Result slice = bench.Run(
                group,
                "calcul complet étalé : une tâche (budget de 50 000 opérations)",
                samples,
                k =>
                {
                    if (sliced.Complete)
                    {
                        slicedGrid.ReplaceAll(null);
                        sliced.Clear();
                        tasks = 0;
                    }

                    sliced.Update(vertical, horizontal, camera, slicedGrid, out _);
                    tasks++;
                },
                reset: k =>
                {
                    slicedGrid.ReplaceAll(null);
                    sliced.Clear();
                });
            sliced.Clear();
            slicedGrid.ReplaceAll(null);
            tasks = 0;
            do
            {
                sliced.Update(vertical, horizontal, camera, slicedGrid, out _);
                tasks++;
            }
            while (!sliced.Complete);

            slice.Note = $"{tasks} tâches par calcul complet";

            // Contours neufs préparés d'avance : leur allocation est celle de PlaneSource, pas de la grille.
            var grownV = new VerticalPlane[4][];
            var grownH = new HorizontalPlane[4][];
            for (int g = 0; g < 4; g++)
            {
                grownV[g] = vertical.ConvertAll(p => Grown(p, 0.05f * (g + 1))).ToArray();
                grownH[g] = horizontal.ConvertAll(p => Grown(p, 0.05f * (g + 1))).ToArray();
            }

            VerticalPlane[] originalV = vertical.ToArray();
            int largest = 0;
            for (int n = 1; n < vertical.Count; n++)
            {
                if (Length(vertical[n]) > Length(vertical[largest]))
                {
                    largest = n;
                }
            }

            bench.RunPair(
                group,
                "croissance (fond) : deux plans changés par mise à jour",
                "croissance : publication (thread principal)",
                samples,
                i =>
                {
                    int v = i % vertical.Count;
                    int h = i % horizontal.Count;
                    vertical[v] = grownV[(i / vertical.Count) % 4][v];
                    horizontal[h] = grownH[(i / horizontal.Count) % 4][h];
                    volumes.Update(vertical, horizontal, camera, grid, out _);
                },
                k => grid.Publish(),
                note: $"calcul complet : {full} opérations",
                reset: k =>
                {
                    vertical.Clear();
                    vertical.AddRange(scene.Vertical);
                    horizontal.Clear();
                    horizontal.AddRange(scene.Horizontal);
                    Visit(grid, volumes, vertical, horizontal, camera);
                });
            bench.RunPair(
                group,
                $"plus grand mur changé (fond), {Length(vertical[largest]):0.0} m",
                "plus grand mur : publication (thread principal)",
                samples,
                i =>
                {
                    vertical[largest] = i % 2 == 0 ? grownV[0][largest] : originalV[largest];
                    volumes.Update(vertical, horizontal, camera, grid, out _);
                },
                k => grid.Publish());

            var mesh = new PlaneOcclusionMesh(new PlaneVoxelizer());
            bench.Run(group, "maillage d'occlusion reconstruit (thread principal)", samples, k => mesh.Build(vertical, horizontal, camera), note: "à chaque changement des plans");
        }

        static long Visit(OccupancyGrid grid, PlaneVolumes volumes, List<VerticalPlane> vertical, List<HorizontalPlane> horizontal, Vector3 camera)
        {
            grid.ReplaceAll(null);
            volumes.Clear();
            volumes.Update(vertical, horizontal, camera, grid, out _);
            grid.Publish();
            return volumes.Visited;
        }

        static float Length(in VerticalPlane plane)
        {
            Vector3[] b = plane.Boundary;
            float length = 0f;
            for (int n = 1; n < b.Length; n++)
            {
                length = System.MathF.Max(length, new Vector2(b[n].X - b[0].X, b[n].Z - b[0].Z).Length());
            }

            return length;
        }

        /// <summary>Même plan, contour neuf, prolongé de <paramref name="grow"/> en hauteur.</summary>
        static VerticalPlane Grown(in VerticalPlane plane, float grow)
        {
            var boundary = (Vector3[])plane.Boundary.Clone();
            float top = float.MinValue;
            foreach (Vector3 p in boundary)
            {
                top = System.MathF.Max(top, p.Y);
            }

            for (int n = 0; n < boundary.Length; n++)
            {
                if (boundary[n].Y == top)
                {
                    boundary[n].Y += grow;
                }
            }

            return VerticalPlane.FromBoundary(plane.Normal, boundary);
        }

        /// <summary>Même plan, contour neuf, élargi de <paramref name="grow"/> en X.</summary>
        static HorizontalPlane Grown(in HorizontalPlane plane, float grow)
        {
            return Scene.Quad(plane.Height, plane.MinX, plane.MinZ, plane.MaxX + grow, plane.MaxZ);
        }
    }
}
