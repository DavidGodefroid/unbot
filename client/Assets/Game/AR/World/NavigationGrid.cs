using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;

namespace Game.AR.World
{
    /// <summary>
    /// Grille de navigation (annexe E) : cases carrées alignées sur l'origine du repère du jeu,
    /// la case (i, j) couvrant [i, i+1) × [j, j+1) fois le côté de case en X et Z. Une case est
    /// libre si elle est sur le sol détecté et qu'aucun voxel n'est plein dans la tranche de
    /// navigation au-dessus d'elle.
    /// <para>C'est un instantané : <see cref="Build"/> le recalcule en entier, sur un thread
    /// quelconque, et rien d'autre ne le modifie. Les lectures n'allouent rien. La construction
    /// lit l'instantané d'occupation : aucune publication ne doit avoir lieu pendant ce temps.</para>
    /// </summary>
    public sealed partial class NavigationGrid
    {
        const byte OnFloor = 1;
        const byte Obstacle = 2;

        readonly WorldSettings _settings;
        readonly List<VoxelIndex> _voxels = new List<VoxelIndex>();
        byte[] _cells = Array.Empty<byte>();
        float[] _clearance = Array.Empty<float>();
        bool[] _columns = Array.Empty<bool>();
        int _minI;
        int _minJ;
        int _floorCells;

        /// <param name="settings">Réglages ; <c>null</c> pour ceux de l'annexe E.</param>
        public NavigationGrid(WorldSettings settings = null)
        {
            _settings = (settings ?? new WorldSettings()).ValidatedCopy();
            CellSize = _settings.NavCellSize;
        }

        /// <summary>Côté d'une case, en mètres.</summary>
        public float CellSize { get; }

        /// <summary>Hauteur du sol, repère de la session, utilisée par la dernière construction.</summary>
        public float FloorHeight { get; private set; }

        /// <summary><see cref="OccupancySnapshot.Version"/> lue par la dernière construction.</summary>
        public int SourceVersion { get; private set; } = -1;

        /// <summary>Nombre de cases en X de la fenêtre construite.</summary>
        public int Width { get; private set; }

        /// <summary>Nombre de cases en Z de la fenêtre construite.</summary>
        public int Depth { get; private set; }

        /// <summary>Indice en X de la première case de la fenêtre.</summary>
        public int MinI => _minI;

        /// <summary>Indice en Z de la première case de la fenêtre.</summary>
        public int MinJ => _minJ;

        /// <summary>Aire des cases sur le sol détecté, libres ou non, en m².</summary>
        public float DetectedFloorArea => _floorCells * CellSize * CellSize;

        /// <summary>Indice de la case qui contient cette coordonnée, arrondi vers le bas.</summary>
        public int Coord(float metres)
        {
            return (int)MathF.Floor(metres / CellSize);
        }

        /// <summary>Vrai si la case (i, j) est sur le sol détecté et sans obstacle.</summary>
        public bool IsFree(int i, int j)
        {
            return Flags(i, j) == OnFloor;
        }

        /// <summary>Vrai si la case (i, j) est sur le sol détecté, libre ou non.</summary>
        public bool IsOnFloor(int i, int j)
        {
            return (Flags(i, j) & OnFloor) != 0;
        }

        /// <summary>Vrai si un voxel est plein dans la tranche de navigation au-dessus de la
        /// case (i, j), qu'elle soit sur le sol ou non (un mur, par exemple).</summary>
        public bool HasObstacle(int i, int j)
        {
            return (Flags(i, j) & Obstacle) != 0;
        }

        /// <summary>Vrai si la case qui contient le point (x, z) est libre. Faux pour un point non fini.</summary>
        public bool IsWalkable(float x, float z)
        {
            // La conversion d'un réel non numérique en entier n'est pas définie.
            return !float.IsNaN(x + z) && Flags(Coord(x), Coord(z)) == OnFloor;
        }

        /// <summary>Vrai si aucun voxel plein de la tranche de navigation n'est à moins de
        /// <paramref name="clearance"/> mètres, à l'horizontale, du centre de la case (i, j).
        /// La distance est mesurée au carré de 10 cm du voxel, donc exacte à un voxel près.</summary>
        public bool HasClearance(int i, int j, float clearance)
        {
            int x = i - _minI;
            int z = j - _minJ;
            if (x < 0 || x >= Width || z < 0 || z >= Depth)
            {
                return true;
            }

            float wanted = MathF.Min(clearance, _settings.MaxClearance);
            return !(_clearance[(z * Width) + x] < wanted * wanted);
        }

        byte Flags(int i, int j)
        {
            int x = i - _minI;
            int z = j - _minJ;
            return x >= 0 && x < Width && z >= 0 && z < Depth ? _cells[(z * Width) + x] : (byte)0;
        }
    }
}
