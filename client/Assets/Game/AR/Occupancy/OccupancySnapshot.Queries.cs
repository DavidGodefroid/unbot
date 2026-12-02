using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Occupancy
{
    /// <content>Lancers de rayon : parcours de voxels par DDA (annexe E, « Requêtes »).</content>
    public sealed partial class OccupancySnapshot
    {
        /// <summary>Premier voxel plein le long du rayon. La distance est celle de l'entrée dans
        /// ce voxel, donc exacte à un voxel près ; elle est nulle si l'origine est dans un voxel
        /// plein. La direction est normalisée ici. Une direction nulle ou non finie, une origine
        /// non finie ou une portée négative ou non numérique ne touchent rien.</summary>
        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            hit = default;
            float length = direction.Length();
            if (!(length > 1e-6f) || float.IsInfinity(length))
            {
                return false;
            }

            Vector3 unit = direction / length;
            if (!Cast(origin, unit, 0f, maxDistance, out float distance, out _))
            {
                return false;
            }

            hit = new GeometryHit(origin + (unit * distance), distance);
            return true;
        }

        /// <summary>Comme <see cref="Raycast"/>, à partir de la distance <paramref name="from"/>
        /// le long d'une direction déjà normalisée, et en rendant le voxel touché : permet à
        /// l'appelant de classer ce voxel puis de reprendre le parcours derrière lui.</summary>
        public bool RaycastVoxel(Vector3 origin, Vector3 unitDirection, float from, float maxDistance, out float distance, out VoxelIndex voxel)
        {
            distance = 0f;
            voxel = default;
            float length = unitDirection.Length();
            return length > 1e-6f && !float.IsInfinity(length) && Cast(origin, unitDirection, from, maxDistance, out distance, out voxel);
        }

        /// <summary>Vrai si aucun voxel plein ne coupe le segment, marge de fin de ligne exclue à
        /// chaque bout (20 cm par défaut). Un segment plus court que deux marges est toujours
        /// dégagé : utiliser <see cref="IsOccupied"/> à ces distances. Un segment dont un bout
        /// n'est pas fini n'est jamais dégagé.</summary>
        public bool IsLineClear(Vector3 a, Vector3 b)
        {
            Vector3 delta = b - a;
            float length = delta.Length();
            if (length <= 2f * _lineEndMargin)
            {
                return true;
            }

            if (float.IsNaN(length) || float.IsInfinity(length))
            {
                return false;
            }

            return !Cast(a, delta / length, _lineEndMargin, length - _lineEndMargin, out _, out _);
        }

        static bool Clip(float origin, float direction, float min, float max, ref float near, ref float far)
        {
            if (MathF.Abs(direction) < 1e-9f)
            {
                return origin >= min && origin <= max;
            }

            float a = (min - origin) / direction;
            float b = (max - origin) / direction;
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            return near <= far;
        }

        /// <summary>Premier voxel plein entre les distances <paramref name="from"/> et
        /// <paramref name="to"/> le long d'une direction unitaire. Le rayon est d'abord réduit à
        /// la boîte englobante des blocs, ce qui borne le parcours même pour une portée infinie.</summary>
        bool Cast(Vector3 origin, Vector3 unit, float from, float to, out float distance, out VoxelIndex voxel)
        {
            distance = 0f;
            voxel = default;
            bool finite = !float.IsNaN(origin.X + origin.Y + origin.Z) && !float.IsInfinity(origin.X + origin.Y + origin.Z);
            if (_blocks.Count == 0 || !finite || !(to >= from)
                || !Clip(origin.X, unit.X, _boundsMin.X, _boundsMax.X, ref from, ref to)
                || !Clip(origin.Y, unit.Y, _boundsMin.Y, _boundsMax.Y, ref from, ref to)
                || !Clip(origin.Z, unit.Z, _boundsMin.Z, _boundsMax.Z, ref from, ref to))
            {
                return false;
            }

            // Amanatides et Woo : on avance d'une face de voxel à la fois, sur l'axe dont la
            // prochaine face est la plus proche. Aucun voxel traversé n'est sauté.
            double size = _layout.Size;
            double px = origin.X + ((double)unit.X * from);
            double py = origin.Y + ((double)unit.Y * from);
            double pz = origin.Z + ((double)unit.Z * from);
            int x = _layout.Coord(px);
            int y = _layout.Coord(py);
            int z = _layout.Coord(pz);
            int stepX = unit.X > 0f ? 1 : -1;
            int stepY = unit.Y > 0f ? 1 : -1;
            int stepZ = unit.Z > 0f ? 1 : -1;
            double deltaX = unit.X != 0f ? size / Math.Abs(unit.X) : double.PositiveInfinity;
            double deltaY = unit.Y != 0f ? size / Math.Abs(unit.Y) : double.PositiveInfinity;
            double deltaZ = unit.Z != 0f ? size / Math.Abs(unit.Z) : double.PositiveInfinity;
            double nextX = unit.X != 0f ? from + ((((x + (unit.X > 0f ? 1 : 0)) * size) - px) / unit.X) : double.PositiveInfinity;
            double nextY = unit.Y != 0f ? from + ((((y + (unit.Y > 0f ? 1 : 0)) * size) - py) / unit.Y) : double.PositiveInfinity;
            double nextZ = unit.Z != 0f ? from + ((((z + (unit.Z > 0f ? 1 : 0)) * size) - pz) / unit.Z) : double.PositiveInfinity;
            double t = from;
            long cachedKey = -1;
            byte[] counts = null;
            while (t <= to)
            {
                long key = _layout.Key(x, y, z);
                if (key != cachedKey)
                {
                    cachedKey = key;
                    _blocks.TryGetValue(key, out counts);
                }

                if (counts != null && counts[_layout.Local(x, y, z)] >= _fullThreshold)
                {
                    distance = (float)t;
                    voxel = new VoxelIndex(x, y, z);
                    return true;
                }

                if (nextX <= nextY && nextX <= nextZ)
                {
                    t = nextX;
                    nextX += deltaX;
                    x += stepX;
                }
                else if (nextY <= nextZ)
                {
                    t = nextY;
                    nextY += deltaY;
                    y += stepY;
                }
                else
                {
                    t = nextZ;
                    nextZ += deltaZ;
                    z += stepZ;
                }
            }

            return false;
        }
    }
}
