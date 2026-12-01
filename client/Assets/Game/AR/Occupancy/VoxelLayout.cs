using System;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <summary>Indices entiers d'un voxel : le voxel (x, y, z) couvre [x, x+1) × [y, y+1) × [z, z+1)
    /// fois la taille de voxel, dans le repère de la grille.</summary>
    public readonly struct VoxelIndex
    {
        public VoxelIndex(int x, int y, int z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public int X { get; }

        public int Y { get; }

        public int Z { get; }
    }

    /// <summary>Découpage de l'espace en voxels et en blocs, commun à la grille et à son
    /// instantané. Les indices sont arrondis vers le bas : le voxel -1 couvre [-taille, 0).</summary>
    internal readonly struct VoxelLayout
    {
        /// <summary>Bits de clé par axe. Les indices de bloc tiennent sur un bit de moins, ce qui
        /// laisse une marge aux parcours qui débordent d'un voxel.</summary>
        const int AxisBits = 21;
        const long AxisMask = (1L << AxisBits) - 1;

        public readonly float VoxelSize;

        /// <summary>Côté d'un voxel en double précision : le diviseur de <see cref="ToVoxels"/>.</summary>
        public readonly double Size;
        public readonly int BlockSize;
        public readonly int Shift;
        public readonly int Mask;
        public readonly int Volume;

        /// <summary>Au-delà de cette distance à l'origine sur un axe, une position est hors grille.</summary>
        public readonly float Limit;

        /// <summary><see cref="Limit"/> en voxels : les indices de voxel sont dans ]-IndexLimit, IndexLimit[.</summary>
        public readonly int IndexLimit;

        public VoxelLayout(OccupancySettings settings)
        {
            VoxelSize = settings.VoxelSize;
            Size = VoxelSize;
            BlockSize = settings.BlockSize;
            Shift = 0;
            while ((1 << Shift) < BlockSize)
            {
                Shift++;
            }

            Mask = BlockSize - 1;
            Volume = BlockSize * BlockSize * BlockSize;
            IndexLimit = (1 << (AxisBits - 2)) * BlockSize;
            Limit = IndexLimit * VoxelSize;
        }

        /// <summary>Coordonnée en mètres vers coordonnée en voxels, non arrondie. Seule conversion
        /// du module : l'écriture, les lectures et le DDA passent tous par elle, donc un point
        /// posé exactement sur une face tombe partout dans le même voxel.</summary>
        public double ToVoxels(double metres)
        {
            return metres / Size;
        }

        /// <summary>Indice du voxel qui contient cette coordonnée, arrondi vers le bas.</summary>
        public int Coord(double metres)
        {
            return (int)Math.Floor(ToVoxels(metres));
        }

        /// <summary>Faux si la position n'est pas finie ou sort de la grille.</summary>
        public bool TryVoxel(Vector3 position, out int x, out int y, out int z)
        {
            if (!(MathF.Abs(position.X) < Limit && MathF.Abs(position.Y) < Limit && MathF.Abs(position.Z) < Limit))
            {
                x = y = z = 0;
                return false;
            }

            x = Coord(position.X);
            y = Coord(position.Y);
            z = Coord(position.Z);
            return true;
        }

        /// <summary>Clé du bloc qui contient ce voxel. Jamais négative.</summary>
        public long Key(int x, int y, int z)
        {
            return (((long)(x >> Shift) & AxisMask) << (2 * AxisBits))
                | (((long)(y >> Shift) & AxisMask) << AxisBits)
                | ((long)(z >> Shift) & AxisMask);
        }

        /// <summary>Rang du voxel dans son bloc.</summary>
        public int Local(int x, int y, int z)
        {
            return ((((y & Mask) << Shift) | (z & Mask)) << Shift) | (x & Mask);
        }

        /// <summary>Premier voxel du bloc désigné par une clé.</summary>
        public VoxelIndex BlockOrigin(long key)
        {
            const int Unused = 64 - AxisBits;
            return new VoxelIndex(
                (int)(key << (Unused - (2 * AxisBits)) >> Unused) << Shift,
                (int)(key << (Unused - AxisBits) >> Unused) << Shift,
                (int)(key << Unused >> Unused) << Shift);
        }
    }
}
