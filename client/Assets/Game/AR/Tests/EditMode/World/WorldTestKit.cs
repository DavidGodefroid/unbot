using System;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;

namespace Game.AR.Tests
{
    /// <summary>Outils des tests du monde : voxels posés à la main dans une grille d'occupation.
    /// Les bornes des boîtes sont des multiples de 10 cm, dans le repère de la session.</summary>
    internal static class WorldTestKit
    {
        public const float Voxel = 0.1f;

        /// <summary>Hauteur du sol de la session dans la plupart des tests : le téléphone a
        /// démarré à 1,3 m du sol.</summary>
        public const float Floor = -1.3f;

        /// <summary>Remplit tous les voxels de la boîte (trois mesures chacun).</summary>
        public static void Fill(OccupancyGrid grid, Vector3 min, Vector3 max)
        {
            Each(min, max, position =>
            {
                grid.MarkHit(position);
                grid.MarkHit(position);
                grid.MarkHit(position);
            });
            Publish(grid);
        }

        /// <summary>Vide tous les voxels de la boîte.</summary>
        public static void Empty(OccupancyGrid grid, Vector3 min, Vector3 max)
        {
            Each(min, max, position =>
            {
                for (int n = 0; n < 8; n++)
                {
                    grid.MarkFree(position);
                }
            });
            Publish(grid);
        }

        /// <summary>Remplit la couche de voxels juste sous <paramref name="height"/> : un sol mesuré.</summary>
        public static void FillFloor(OccupancyGrid grid, float height, float minX, float minZ, float maxX, float maxZ)
        {
            Fill(grid, new Vector3(minX, height - Voxel, minZ), new Vector3(maxX, height, maxZ));
        }

        /// <summary>Boîte posée sur le sol de la session, bornes données dans le repère du jeu.</summary>
        public static void FillOnFloor(OccupancyGrid grid, Vector3 gameMin, Vector3 gameMax, float floor = Floor)
        {
            Fill(grid, gameMin + new Vector3(0f, floor, 0f), gameMax + new Vector3(0f, floor, 0f));
        }

        public static void Publish(OccupancyGrid grid)
        {
            grid.Commit(Vector3.Zero);
            grid.Publish();
        }

        /// <summary>Grille de navigation construite sur un plan de sol rectangulaire.</summary>
        public static NavigationGrid Navigation(
            OccupancyGrid grid, float minX, float minZ, float maxX, float maxZ, WorldSettings settings = null, float floor = Floor)
        {
            var navigation = new NavigationGrid(settings);
            navigation.Build(grid.Snapshot, new[] { HorizontalPlane.FromBounds(floor, minX, minZ, maxX, maxZ) }, floor, Vector3.Zero);
            return navigation;
        }

        static void Each(Vector3 min, Vector3 max, Action<Vector3> action)
        {
            for (int y = Index(min.Y); y < Index(max.Y); y++)
            {
                for (int z = Index(min.Z); z < Index(max.Z); z++)
                {
                    for (int x = Index(min.X); x < Index(max.X); x++)
                    {
                        action(new Vector3((x + 0.5f) * Voxel, (y + 0.5f) * Voxel, (z + 0.5f) * Voxel));
                    }
                }
            }
        }

        static int Index(float metres)
        {
            return (int)MathF.Round(metres / Voxel);
        }
    }
}
