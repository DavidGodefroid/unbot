using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;

namespace Game.AR.World
{
    /// <content>Construction à partir de l'instantané d'occupation et des plans.</content>
    public sealed partial class NavigationGrid
    {
        /// <summary>
        /// Recalcule toute la grille. Une case porte un obstacle si le centre d'un voxel plein
        /// tombe dedans et que ce voxel mord sur la tranche de navigation, même d'un
        /// millimètre (annexe E : « aucun voxel plein entre 0,2 m et 1,8 m » ; ADR 0004
        /// amendée). Avec des voxels de 10 cm, un objet de plus de 20 cm bloque donc toujours
        /// sa case ; un objet de 11 à 20 cm peut la bloquer à tort, selon la hauteur du sol
        /// dans ses voxels. Elle est sur le sol détecté si elle est
        /// entièrement couverte par un plan à la hauteur du sol, ou, avec
        /// <see cref="WorldSettings.VoxelFloorSupport"/>, si elle est sans obstacle et qu'un
        /// voxel plein y est mesuré à la hauteur du sol. Rien n'est sur le sol à plus de
        /// <see cref="WorldSettings.GridRadius"/> du centre, ou de
        /// <see cref="WorldSettings.PlaneFloorMaxDistance"/> si les plans valident le sol au-delà
        /// de la grille (plans seuls : il n'y a pas de voxel là-bas).
        /// </summary>
        /// <param name="snapshot">Instantané d'occupation, non publié pendant l'appel.</param>
        /// <param name="planes">Plans horizontaux, repère de la session ; peut être <c>null</c>.</param>
        /// <param name="floorHeight">Hauteur du sol, repère de la session.</param>
        /// <param name="center">Position du joueur, repère de la session : centre de la fenêtre.</param>
        public void Build(OccupancySnapshot snapshot, IReadOnlyList<HorizontalPlane> planes, float floorHeight, Vector3 center)
        {
            float voxel = snapshot.VoxelSize;
            float reach = _settings.PlaneFloorBeyondGrid ? _settings.PlaneFloorMaxDistance : _settings.GridRadius;
            FloorHeight = floorHeight;
            SourceVersion = snapshot.Version;
            _floorCells = 0;
            _voxels.Clear();
            int obstacles = snapshot.CopyFullVoxels(floorHeight + _settings.NavSliceMin, floorHeight + _settings.NavSliceMax, _voxels);
            if (_settings.VoxelFloorSupport)
            {
                float band = _settings.VoxelFloorBand;
                snapshot.CopyFullVoxels(floorHeight - band, floorHeight + band, _voxels);
            }

            // Fenêtre : ce que couvrent les voxels et les plans du sol, borné à la portée.
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            for (int n = 0; n < _voxels.Count; n++)
            {
                var corner = new Vector2(_voxels[n].X, _voxels[n].Z);
                min = Vector2.Min(min, corner * voxel);
                max = Vector2.Max(max, (corner + Vector2.One) * voxel);
            }

            int planeCount = planes != null ? planes.Count : 0;
            for (int n = 0; n < planeCount; n++)
            {
                if (IsFloorLevel(planes[n]))
                {
                    min = Vector2.Min(min, new Vector2(planes[n].MinX, planes[n].MinZ));
                    max = Vector2.Max(max, new Vector2(planes[n].MaxX, planes[n].MaxZ));
                }
            }

            var middle = new Vector2(center.X, center.Z);
            min = Vector2.Max(min, middle - new Vector2(reach));
            max = Vector2.Min(max, middle + new Vector2(reach));
            if (!(min.X < max.X && min.Y < max.Y))
            {
                // Rien de connu à portée, ou centre non fini.
                Width = 0;
                Depth = 0;
                return;
            }

            _minI = Coord(min.X);
            _minJ = Coord(min.Y);
            Width = (int)MathF.Ceiling(max.X / CellSize) - _minI;
            Depth = (int)MathF.Ceiling(max.Y / CellSize) - _minJ;
            int count = Width * Depth;
            if (_cells.Length < count)
            {
                _cells = new byte[count];
                _clearance = new float[count];
            }

            Array.Clear(_cells, 0, count);
            Array.Fill(_clearance, float.PositiveInfinity, 0, count);
            MarkObstacles(obstacles, voxel);
            for (int n = 0; n < planeCount; n++)
            {
                if (IsFloorLevel(planes[n]))
                {
                    MarkPlane(planes[n], middle, reach);
                }
            }

            // Sol mesuré par la profondeur : jamais au-delà de la grille d'occupation.
            float grid = _settings.GridRadius;
            for (int n = obstacles; n < _voxels.Count; n++)
            {
                float x = (_voxels[n].X + 0.5f) * voxel;
                float z = (_voxels[n].Z + 0.5f) * voxel;
                int i = Coord(x) - _minI;
                int j = Coord(z) - _minJ;
                if (i >= 0 && i < Width && j >= 0 && j < Depth && _cells[(j * Width) + i] == 0
                    && Vector2.DistanceSquared(new Vector2(x, z), middle) <= grid * grid)
                {
                    _cells[(j * Width) + i] = OnFloor;
                }
            }

            for (int n = 0; n < count; n++)
            {
                _floorCells += _cells[n] & OnFloor;
            }
        }

        /// <summary>Vide la grille : aucune case n'est sur le sol.</summary>
        public void Clear(int sourceVersion)
        {
            SourceVersion = sourceVersion;
            Width = 0;
            Depth = 0;
            _floorCells = 0;
        }

        bool IsFloorLevel(in HorizontalPlane plane)
        {
            return plane.Area > 0f && MathF.Abs(plane.Height - FloorHeight) <= _settings.FloorLevelTolerance;
        }

        /// <summary>Marque les cases qui portent un voxel plein de la tranche de navigation, et
        /// met à jour le dégagement des cases voisines, une fois par colonne de voxels.</summary>
        void MarkObstacles(int obstacles, float voxel)
        {
            int firstX = (int)MathF.Floor(_minI * CellSize / voxel) - 1;
            int firstZ = (int)MathF.Floor(_minJ * CellSize / voxel) - 1;
            int columnsX = (int)MathF.Ceiling(Width * CellSize / voxel) + 3;
            int columnsZ = (int)MathF.Ceiling(Depth * CellSize / voxel) + 3;
            if (_columns.Length < columnsX * columnsZ)
            {
                _columns = new bool[columnsX * columnsZ];
            }

            Array.Clear(_columns, 0, columnsX * columnsZ);
            for (int n = 0; n < obstacles; n++)
            {
                int cx = _voxels[n].X - firstX;
                int cz = _voxels[n].Z - firstZ;
                if (cx < 0 || cx >= columnsX || cz < 0 || cz >= columnsZ || _columns[(cz * columnsX) + cx])
                {
                    continue;
                }

                _columns[(cz * columnsX) + cx] = true;
                float x0 = _voxels[n].X * voxel;
                float z0 = _voxels[n].Z * voxel;
                int i = Coord(x0 + (0.5f * voxel)) - _minI;
                int j = Coord(z0 + (0.5f * voxel)) - _minJ;
                if (i >= 0 && i < Width && j >= 0 && j < Depth)
                {
                    _cells[(j * Width) + i] |= Obstacle;
                }

                Stamp(x0, z0, x0 + voxel, z0 + voxel);
            }
        }

        /// <summary>Abaisse le dégagement des cases proches du carré d'un voxel plein.</summary>
        void Stamp(float x0, float z0, float x1, float z1)
        {
            float reach = _settings.MaxClearance;
            int i0 = Math.Max(0, Coord(x0 - reach) - _minI);
            int i1 = Math.Min(Width - 1, Coord(x1 + reach) - _minI);
            int j0 = Math.Max(0, Coord(z0 - reach) - _minJ);
            int j1 = Math.Min(Depth - 1, Coord(z1 + reach) - _minJ);
            for (int j = j0; j <= j1; j++)
            {
                float z = (j + _minJ + 0.5f) * CellSize;
                float dz = MathF.Max(0f, MathF.Max(z0 - z, z - z1));
                for (int i = i0; i <= i1; i++)
                {
                    float x = (i + _minI + 0.5f) * CellSize;
                    float dx = MathF.Max(0f, MathF.Max(x0 - x, x - x1));
                    int index = (j * Width) + i;
                    _clearance[index] = MathF.Min(_clearance[index], (dx * dx) + (dz * dz));
                }
            }
        }

        /// <summary>Met sur le sol les cases entièrement couvertes par le plan et à portée du centre.</summary>
        void MarkPlane(in HorizontalPlane plane, Vector2 middle, float reach)
        {
            // Comme FakeWorldGeometry : seules les cases entièrement sur le sol comptent, à un
            // millième de case près pour les bords posés sur la grille.
            float slack = 1e-3f * CellSize;
            int i0 = Math.Max(0, Coord(plane.MinX) - _minI);
            int i1 = Math.Min(Width - 1, Coord(plane.MaxX) - _minI);
            int j0 = Math.Max(0, Coord(plane.MinZ) - _minJ);
            int j1 = Math.Min(Depth - 1, Coord(plane.MaxZ) - _minJ);
            for (int j = j0; j <= j1; j++)
            {
                float z = (j + _minJ) * CellSize;
                for (int i = i0; i <= i1; i++)
                {
                    float x = (i + _minI) * CellSize;
                    var cellCenter = new Vector2(x + (0.5f * CellSize), z + (0.5f * CellSize));
                    if (Vector2.DistanceSquared(cellCenter, middle) <= reach * reach
                        && plane.ContainsRectangle(x + slack, z + slack, x + CellSize - slack, z + CellSize - slack))
                    {
                        _cells[(j * Width) + i] |= OnFloor;
                    }
                }
            }
        }
    }
}
