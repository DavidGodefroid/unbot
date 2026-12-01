using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.Core.Contracts;

namespace Game.AR.World
{
    /// <summary>
    /// Points d'apparition et de couverture (annexes B et E), avec la sémantique et l'ordre de
    /// <c>FakeWorldGeometry</c> : centres de cases de la zone du joueur, du plus proche au plus
    /// loin, puis par numéro de case. Les lignes de vue sont lancées dans cet ordre et seulement
    /// tant qu'il manque des résultats. Les positions rendues sont dans le repère du jeu, y = 0.
    /// Un seul thread à la fois ; aucune allocation tant que la grille ne grandit pas.
    /// </summary>
    public sealed class PointFinder
    {
        const ulong Deferred = 1UL << 63;

        ulong[] _keys = Array.Empty<ulong>();

        /// <summary>
        /// Case de la zone du joueur dont le centre est entre les deux distances de la requête
        /// et à <see cref="SpawnQuery.ObstacleClearance"/> au moins de tout voxel plein de la
        /// tranche de navigation. Si la requête le demande, les points sans ligne dégagée entre
        /// <see cref="SpawnQuery.Around"/> et le point visé à <paramref name="sightHeight"/>
        /// au-dessus du sol passent en premier.
        /// </summary>
        public int FindSpawnPoints(
            NavigationGrid grid,
            PlayableZone zone,
            OccupancySnapshot occupancy,
            in SpawnQuery query,
            float sightHeight,
            IList<Vector3> results)
        {
            Vector3 around = query.Around;
            int count = 0;
            if (Window(grid, around, query.MaxDistance, out int i0, out int i1, out int j0, out int j1))
            {
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        float distance = Distance(grid, i, j, around);
                        if (zone.Contains(i, j) && distance >= query.MinDistance && distance <= query.MaxDistance
                            && grid.HasClearance(i, j, query.ObstacleClearance))
                        {
                            _keys[count++] = Key(grid, distance, i, j);
                        }
                    }
                }
            }

            Array.Sort(_keys, 0, count);
            int added = 0;
            float floor = grid.FloorHeight;
            var eye = new Vector3(around.X, around.Y + floor, around.Z);
            for (int n = 0; n < count && added < query.MaxResults; n++)
            {
                Vector3 center = Center(grid, _keys[n]);
                if (query.PreferOutOfSight && occupancy.IsLineClear(eye, new Vector3(center.X, floor + sightHeight, center.Z)))
                {
                    _keys[n] |= Deferred;
                    continue;
                }

                results.Add(center);
                added++;
            }

            // Les points en vue, mis de côté au premier passage, dans le même ordre.
            for (int n = 0; n < count && added < query.MaxResults; n++)
            {
                if ((_keys[n] & Deferred) != 0)
                {
                    results.Add(Center(grid, _keys[n]));
                    added++;
                }
            }

            return added;
        }

        /// <summary>
        /// Case de la zone du joueur dans le rayon, dont une des huit voisines porte un obstacle
        /// (mur compris), et d'où la ligne vers la menace est coupée à la hauteur de sonde.
        /// Plus strict que <c>FakeWorldGeometry</c>, qui accepte toute case libre : une case
        /// libre hors de la zone du joueur (l'intérieur d'un meuble dont seul le tour a été vu)
        /// n'est atteignable par aucun chemin.
        /// </summary>
        public int FindCoverPoints(
            NavigationGrid grid,
            PlayableZone zone,
            OccupancySnapshot occupancy,
            in CoverQuery query,
            IList<Vector3> results)
        {
            Vector3 around = query.Around;
            int count = 0;
            if (Window(grid, around, query.Radius, out int i0, out int i1, out int j0, out int j1))
            {
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        float distance = Distance(grid, i, j, around);
                        if (zone.Contains(i, j) && distance <= query.Radius && HasObstacleNextTo(grid, i, j))
                        {
                            _keys[count++] = Key(grid, distance, i, j);
                        }
                    }
                }
            }

            Array.Sort(_keys, 0, count);
            int added = 0;
            float floor = grid.FloorHeight;
            var threat = new Vector3(query.Threat.X, query.Threat.Y + floor, query.Threat.Z);
            for (int n = 0; n < count && added < query.MaxResults; n++)
            {
                Vector3 center = Center(grid, _keys[n]);
                if (!occupancy.IsLineClear(new Vector3(center.X, floor + query.ProbeHeight, center.Z), threat))
                {
                    results.Add(center);
                    added++;
                }
            }

            return added;
        }

        static bool HasObstacleNextTo(NavigationGrid grid, int i, int j)
        {
            for (int dj = -1; dj <= 1; dj++)
            {
                for (int di = -1; di <= 1; di++)
                {
                    if (grid.HasObstacle(i + di, j + dj))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        static float Distance(NavigationGrid grid, int i, int j, Vector3 around)
        {
            float dx = ((i + 0.5f) * grid.CellSize) - around.X;
            float dz = ((j + 0.5f) * grid.CellSize) - around.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }

        /// <summary>Clé de tri : distance, puis numéro de case (rangées en Z, puis colonnes en X).
        /// Les bits d'un réel positif se rangent dans le même ordre que sa valeur ; le bit de
        /// poids fort reste libre pour <see cref="Deferred"/>.</summary>
        static ulong Key(NavigationGrid grid, float distance, int i, int j)
        {
            uint index = (uint)(((j - grid.MinJ) * grid.Width) + (i - grid.MinI));
            return ((ulong)(uint)BitConverter.SingleToInt32Bits(distance) << 32) | index;
        }

        static Vector3 Center(NavigationGrid grid, ulong key)
        {
            int index = (int)(key & 0xFFFFFFFFUL);
            return new Vector3(
                ((index % grid.Width) + grid.MinI + 0.5f) * grid.CellSize,
                0f,
                ((index / grid.Width) + grid.MinJ + 0.5f) * grid.CellSize);
        }

        /// <summary>Cases de la grille à moins de <paramref name="radius"/> du point, en indices
        /// absolus. Borné à la fenêtre avant la conversion en entier : un rayon infini ou énorme
        /// ne déborde pas. Faux si la fenêtre est vide ou le point non fini.</summary>
        bool Window(NavigationGrid grid, Vector3 around, float radius, out int i0, out int i1, out int j0, out int j1)
        {
            float size = grid.CellSize;
            float x0 = MathF.Max(grid.MinI * size, around.X - radius);
            float x1 = MathF.Min((grid.MinI + grid.Width) * size, around.X + radius);
            float z0 = MathF.Max(grid.MinJ * size, around.Z - radius);
            float z1 = MathF.Min((grid.MinJ + grid.Depth) * size, around.Z + radius);
            i0 = j0 = 0;
            i1 = j1 = -1;
            if (grid.Width == 0 || grid.Depth == 0 || !(x0 <= x1) || !(z0 <= z1))
            {
                return false;
            }

            i0 = Math.Max(grid.MinI, grid.Coord(x0));
            i1 = Math.Min(grid.MinI + grid.Width - 1, grid.Coord(x1));
            j0 = Math.Max(grid.MinJ, grid.Coord(z0));
            j1 = Math.Min(grid.MinJ + grid.Depth - 1, grid.Coord(z1));
            int cells = grid.Width * grid.Depth;
            if (_keys.Length < cells)
            {
                _keys = new ulong[cells];
            }

            return true;
        }
    }
}
