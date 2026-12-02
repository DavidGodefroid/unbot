using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <summary>
    /// Copie stable de la grille d'occupation, lue par le jeu (annexe E). Elle ne change que
    /// pendant <see cref="OccupancyGrid.Publish"/> : entre deux publications, ses requêtes ne
    /// voient rien de l'intégration en cours sur la grille d'écriture, ne prennent aucun verrou
    /// et n'allouent rien. Plusieurs threads peuvent la lire en même temps, tant qu'aucun ne
    /// publie.
    /// </summary>
    public sealed partial class OccupancySnapshot
    {
        readonly VoxelLayout _layout;
        readonly byte _fullThreshold;
        readonly float _lineEndMargin;
        readonly Dictionary<long, byte[]> _blocks = new Dictionary<long, byte[]>();
        readonly Stack<byte[]> _pool = new Stack<byte[]>();
        Vector3 _boundsMin;
        Vector3 _boundsMax;

        internal OccupancySnapshot(OccupancySettings settings, VoxelLayout layout)
        {
            _layout = layout;
            _fullThreshold = (byte)settings.FullThreshold;
            _lineEndMargin = settings.LineEndMargin;
        }

        public float VoxelSize => _layout.VoxelSize;

        /// <summary>Nombre de blocs copiés.</summary>
        public int BlockCount => _blocks.Count;

        /// <summary>Augmente à chaque publication qui change un compteur : permet de ne
        /// recalculer la grille de navigation que si la géométrie a changé.</summary>
        public int Version { get; private set; }

        /// <summary>Vrai si le compteur de ce voxel atteint le seuil.</summary>
        public bool IsVoxelFull(int x, int y, int z)
        {
            return _blocks.TryGetValue(_layout.Key(x, y, z), out byte[] counts)
                && counts[_layout.Local(x, y, z)] >= _fullThreshold;
        }

        /// <summary>Vrai si le voxel qui contient ce point est plein. Faux hors grille.</summary>
        public bool IsOccupied(Vector3 position)
        {
            return _layout.TryVoxel(position, out int x, out int y, out int z) && IsVoxelFull(x, y, z);
        }

        /// <summary>Ajoute à <paramref name="results"/> les voxels pleins qui mordent sur la
        /// tranche de hauteur [<paramref name="minY"/>, <paramref name="maxY"/>[, en mètres dans
        /// le repère de la grille, sans ordre garanti. Renvoie le nombre de voxels ajoutés.
        /// Sert à construire la grille de navigation.</summary>
        public int CopyFullVoxels(float minY, float maxY, List<VoxelIndex> results)
        {
            int first = _layout.Coord(MathF.Max(minY, -_layout.Limit));
            int last = (int)Math.Ceiling(_layout.ToVoxels(MathF.Min(maxY, _layout.Limit))) - 1;
            return CopyFullLayers(first, last, results);
        }

        /// <summary>Ajoute à <paramref name="results"/> les voxels pleins dont le centre est dans
        /// la tranche de hauteur [<paramref name="minY"/>, <paramref name="maxY"/>[, en mètres
        /// dans le repère de la grille, sans ordre garanti. Renvoie le nombre de voxels ajoutés.
        /// Sert aux obstacles de la navigation : un voxel qui ne fait que mordre sur le bas de la
        /// tranche (objet de 13 à 20 cm sous un sol hors des limites de voxel) n'en est pas un.</summary>
        public int CopyFullVoxelCenters(float minY, float maxY, List<VoxelIndex> results)
        {
            double low = _layout.ToVoxels(MathF.Max(minY, -_layout.Limit)) - 0.5;
            double high = _layout.ToVoxels(MathF.Min(maxY, _layout.Limit)) - 0.5;
            return CopyFullLayers((int)Math.Ceiling(low), (int)Math.Ceiling(high) - 1, results);
        }

        int CopyFullLayers(int first, int last, List<VoxelIndex> results)
        {
            int size = _layout.BlockSize;
            int added = 0;
            foreach (KeyValuePair<long, byte[]> pair in _blocks)
            {
                VoxelIndex origin = _layout.BlockOrigin(pair.Key);
                int y0 = Math.Max(first, origin.Y);
                int y1 = Math.Min(last, origin.Y + size - 1);
                for (int y = y0; y <= y1; y++)
                {
                    for (int z = origin.Z; z < origin.Z + size; z++)
                    {
                        int row = _layout.Local(origin.X, y, z);
                        for (int i = 0; i < size; i++)
                        {
                            if (pair.Value[row + i] >= _fullThreshold)
                            {
                                results.Add(new VoxelIndex(origin.X + i, y, z));
                                added++;
                            }
                        }
                    }
                }
            }

            return added;
        }

        /// <summary>Remplace le contenu d'un bloc, ou le retire si <paramref name="counts"/> est nul.</summary>
        internal void SetBlock(long key, byte[] counts)
        {
            if (_blocks.TryGetValue(key, out byte[] copy))
            {
                if (counts == null)
                {
                    _blocks.Remove(key);
                    _pool.Push(copy);
                    return;
                }
            }
            else if (counts == null)
            {
                return;
            }
            else
            {
                copy = _pool.Count > 0 ? _pool.Pop() : new byte[counts.Length];
                _blocks.Add(key, copy);
            }

            Buffer.BlockCopy(counts, 0, copy, 0, counts.Length);
        }

        /// <summary>Clôt une publication : recalcule la boîte englobante des blocs.</summary>
        internal void EndPublish()
        {
            Version++;
            Vector3 min = new Vector3(float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity);
            foreach (long key in _blocks.Keys)
            {
                VoxelIndex origin = _layout.BlockOrigin(key);
                Vector3 corner = new Vector3(origin.X, origin.Y, origin.Z);
                min = Vector3.Min(min, corner);
                max = Vector3.Max(max, corner + new Vector3(_layout.BlockSize));
            }

            _boundsMin = min * _layout.VoxelSize;
            _boundsMax = max * _layout.VoxelSize;
        }
    }
}
