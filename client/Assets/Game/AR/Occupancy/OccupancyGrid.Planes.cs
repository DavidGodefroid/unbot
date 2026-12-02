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
    }
}
