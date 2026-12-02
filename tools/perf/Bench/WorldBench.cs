using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Perf
{
    /// <summary>
    /// Requêtes de la simulation sur la grille scannée au niveau A (<see cref="ArWorldGeometry"/>),
    /// et reconstruction de la navigation (au plus toutes les 0,25 s dans <c>ArWorld</c>).
    /// </summary>
    internal static class WorldBench
    {
        public const int Robots = 12;

        public static ArWorldGeometry Run(Bench bench, Scene scene, OccupancyGrid grid, BalanceConfig config, int samples)
        {
            string group = $"Requêtes et navigation — {scene.Name}";
            var world = new ArWorldGeometry(grid.Snapshot);
            world.SetPlayer(scene.Player);
            var planes = new[] { scene.FloorPlane };
            int version = 0;
            Result[] navigation = bench.RunPair(
                group,
                "navigation : PrepareBuild + BuildBack (fond)",
                "navigation : Swap puis zone du joueur (thread de la simulation)",
                samples,
                k =>
                {
                    world.PrepareBuild(planes, ++version);
                    world.BuildBack();
                },
                k =>
                {
                    world.Swap();
                    _ = world.PlayableArea;
                });
            navigation[0].Note = $"{world.PlayableArea:0} m² jouables, {world.Navigation.Width} × {world.Navigation.Depth} cases de 20 cm";

            // Douze robots autour du joueur, canon à 1 m : ce que la simulation demande à chaque pas
            // au plus (une ligne de vue par robot, un tir du joueur, douze tirs de robots).
            var muzzles = new Vector3[Robots];
            uint seed = 7u;
            for (int n = 0; n < Robots; n++)
            {
                float angle = n * 2f * System.MathF.PI / Robots;
                float distance = 3f + (Next(ref seed) % 6);
                muzzles[n] = scene.Player + new Vector3(System.MathF.Cos(angle) * distance, -0.6f, System.MathF.Sin(angle) * distance);
            }

            Vector3 eye = scene.Player;
            bench.Run(group, $"{Robots} IsLineClear (robot → caméra)", samples * 10, k =>
            {
                for (int n = 0; n < Robots; n++)
                {
                    world.IsLineClear(muzzles[n], eye);
                }
            });
            bench.Run(group, $"{Robots + 1} Raycast de 15 m (tirs)", samples * 10, k =>
            {
                world.Raycast(eye, Vector3.Normalize(muzzles[0] - eye), 15f, out _);
                for (int n = 0; n < Robots; n++)
                {
                    world.Raycast(muzzles[n], Vector3.Normalize(eye - muzzles[n]), 15f, out _);
                }
            });

            var results = new List<Vector3>(64);
            RobotsConfig robots = config.Robots;
            SpawnConfig spawn = config.Spawn;
            bench.Run(group, "FindCoverPoints (réglages de balance/, 16 candidats)", samples * 2, i =>
            {
                results.Clear();
                Vector3 from = new Vector3(muzzles[i % Robots].X, 0f, muzzles[i % Robots].Z);
                world.FindCoverPoints(new CoverQuery(from, robots.CoverSearchRadiusMeters, eye, robots.CoverProbeHeightMeters, 16), results);
            });
            bench.Run(group, "FindSpawnPoints (réglages de balance/, 32 candidats, hors de vue)", samples, k =>
            {
                results.Clear();
                world.FindSpawnPoints(new SpawnQuery(eye, spawn.SpawnMinDistanceMeters, robots.MaxEngageDistanceMeters, spawn.SpawnObstacleClearanceMeters, true, 32), results);
            });
            return world;
        }

        static uint Next(ref uint seed)
        {
            seed = unchecked((seed * 1664525u) + 1013904223u);
            return seed >> 16;
        }
    }
}
