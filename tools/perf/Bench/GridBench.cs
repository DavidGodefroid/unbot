using System.Collections.Generic;
using Game.AR.Occupancy;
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
    }
}
