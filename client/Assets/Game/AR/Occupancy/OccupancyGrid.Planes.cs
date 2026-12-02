using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <content>Contenu imposé : la grille du niveau C, faite des plans détectés.</content>
    public sealed partial class OccupancyGrid
    {
        /// <summary>
        /// Remplace tout le contenu de la grille : les voxels qui contiennent ces points sont
        /// pleins (compteur au plafond), tous les autres vides. Sert au niveau C, sans profondeur,
        /// où la grille est recalculée depuis les plans détectés à chaque changement (annexe E).
        /// Les mesures en attente sont jetées. Les blocs changés seront recopiés au prochain
        /// <see cref="Publish"/>. Un point hors grille est ignoré.
        /// </summary>
        public void ReplaceAll(IReadOnlyList<Vector3> fullPoints)
        {
            foreach (Block block in _blocks.Values)
            {
                Array.Clear(block.Counts, 0, block.Counts.Length);
                Array.Clear(block.Marks, 0, block.Marks.Length);
                block.NonZero = 0;
                block.Touched = false;
                _changed.Add(block.Key);
                _pool.Push(block);
            }

            _blocks.Clear();
            _touched.Clear();
            _removed.Clear();
            _hitPairCount = 0;
            _cachedKey = -1;
            _cachedBlock = null;
            byte full = (byte)_settings.CounterMax;
            for (int n = 0; fullPoints != null && n < fullPoints.Count; n++)
            {
                if (!_layout.TryVoxel(fullPoints[n], out int x, out int y, out int z))
                {
                    continue;
                }

                long key = _layout.Key(x, y, z);
                if (!_blocks.TryGetValue(key, out Block block))
                {
                    block = _pool.Count > 0 ? _pool.Pop() : new Block(_layout.Volume);
                    block.Key = key;
                    _blocks.Add(key, block);
                    _changed.Add(key);
                }

                int index = _layout.Local(x, y, z);
                if (block.Counts[index] == 0)
                {
                    block.NonZero++;
                }

                block.Counts[index] = full;
            }
        }

        /// <summary>
        /// Rend plein (compteur au plafond) ou vide le voxel qui contient ce point, sans toucher
        /// aux autres : la mise à jour du niveau C plan par plan (<c>PlaneVolumes</c>). Le bloc
        /// changé sera recopié au prochain <see cref="Publish"/> ; un bloc vidé est rendu. Un point
        /// hors grille est ignoré. À ne pas mêler aux mesures de profondeur d'une même image.
        /// </summary>
        /// <returns>Vrai si le voxel a changé.</returns>
        public bool SetFull(Vector3 point, bool full)
        {
            return _layout.TryVoxel(point, out int x, out int y, out int z) && SetFull(x, y, z, full);
        }

        /// <summary>Même chose, voxel donné par ses indices (<see cref="VoxelLayout.TryVoxel"/>).
        /// Le bloc du dernier voxel écrit reste en cache : les voxels d'un plan, voisins, ne
        /// cherchent leur bloc dans la table qu'une fois par bloc et non une fois par voxel.</summary>
        internal bool SetFull(int x, int y, int z, bool full)
        {
            long key = _layout.Key(x, y, z);
            if (key != _cachedKey)
            {
                _cachedKey = key;
                _blocks.TryGetValue(key, out _cachedBlock);
            }

            Block block = _cachedBlock;
            if (block == null)
            {
                if (!full)
                {
                    return false;
                }

                block = _pool.Count > 0 ? _pool.Pop() : new Block(_layout.Volume);
                block.Key = key;
                _blocks.Add(key, block);
                _cachedBlock = block;
            }

            int index = _layout.Local(x, y, z);
            byte before = block.Counts[index];
            byte after = full ? (byte)_settings.CounterMax : (byte)0;
            if (before == after)
            {
                return false;
            }

            block.Counts[index] = after;
            block.NonZero += (after != 0 ? 1 : 0) - (before != 0 ? 1 : 0);
            if (key != _changedKey)
            {
                // Une fois par suite de voxels du même bloc, pas une fois par voxel.
                _changed.Add(key);
                _changedKey = key;
            }

            if (block.NonZero == 0)
            {
                _blocks.Remove(key);
                _pool.Push(block);
                _cachedBlock = null;
            }

            return true;
        }
    }
}
