using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <summary>
    /// Grille d'occupation creuse, côté écriture (annexe E) : un compteur par voxel, rangé en
    /// blocs indexés par table de hachage. Sans dépendance à Unity. Un seul thread à la fois
    /// l'utilise ; les lectures du jeu passent par l'instantané.
    /// <para>Annexe E à la lettre : chaque mesure retenue ajoute 1 au voxel touché, chaque rayon
    /// retire 1 à chaque voxel qu'il traverse. Pour que le résultat ne dépende pas de l'ordre
    /// des échantillons d'une image, les +1 et les -1 sont d'abord cumulés par voxel, puis
    /// <see cref="Commit"/> applique la somme, bornée entre 0 et le plafond.</para>
    /// </summary>
    public sealed partial class OccupancyGrid
    {
        readonly OccupancySettings _settings;
        readonly VoxelLayout _layout;
        readonly Dictionary<long, Block> _blocks = new Dictionary<long, Block>();
        readonly List<Block> _touched = new List<Block>();
        readonly List<Block> _removed = new List<Block>();
        readonly HashSet<long> _changed = new HashSet<long>();
        readonly Stack<Block> _pool = new Stack<Block>();
        const int MaxDelta = short.MaxValue;

        long _cachedKey = -1;
        Block _cachedBlock;

        /// <param name="settings">Réglages ; <c>null</c> pour ceux de l'annexe E.</param>
        public OccupancyGrid(OccupancySettings settings = null)
        {
            _settings = (settings ?? new OccupancySettings()).ValidatedCopy();
            _layout = new VoxelLayout(_settings);
        }

        public float VoxelSize => _layout.VoxelSize;

        /// <summary>Nombre de blocs alloués.</summary>
        public int BlockCount => _blocks.Count;

        /// <summary>Compteur du voxel qui contient ce point, sans les mesures de l'image en cours.</summary>
        public int GetCount(Vector3 position)
        {
            if (!_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                return 0;
            }

            return _blocks.TryGetValue(_layout.Key(x, y, z), out Block block) ? block.Counts[_layout.Local(x, y, z)] : 0;
        }

        /// <summary>Ajoute une mesure « touché » au voxel qui contient ce point : une surface y
        /// est mesurée (+1 au prochain <see cref="Commit"/>). Sans effet hors grille.</summary>
        public void MarkHit(Vector3 position)
        {
            if (_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                Add(x, y, z, 1);
            }
        }

        /// <summary>Ajoute une mesure « traversé » au voxel qui contient ce point : un rayon est
        /// passé derrière lui (-1 au prochain <see cref="Commit"/>). Sans effet hors grille.</summary>
        public void MarkFree(Vector3 position)
        {
            if (_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                Add(x, y, z, -1);
            }
        }

        /// <summary>Termine une image : ajoute à chaque compteur la somme de ses mesures (bornée
        /// entre 0 et le plafond), puis supprime les blocs vides et ceux dont le centre est à plus
        /// du rayon de conservation du joueur.</summary>
        public void Commit(Vector3 playerPosition)
        {
            for (int n = 0; n < _touched.Count; n++)
            {
                Block block = _touched[n];
                block.Touched = false;
                if (Apply(block))
                {
                    _changed.Add(block.Key);
                }

                if (block.NonZero == 0)
                {
                    _removed.Add(block);
                }
            }

            _touched.Clear();
            float radius = _settings.KeepRadius;
            float half = 0.5f * _layout.BlockSize;
            // Une position de joueur non finie ou hors grille ne supprime rien.
            bool known = _layout.TryVoxel(playerPosition, out _, out _, out _);
            foreach (Block block in _blocks.Values)
            {
                VoxelIndex origin = _layout.BlockOrigin(block.Key);
                Vector3 center = new Vector3(origin.X + half, origin.Y + half, origin.Z + half) * _layout.VoxelSize;
                if (known && block.NonZero != 0 && Vector3.DistanceSquared(center, playerPosition) > radius * radius)
                {
                    _removed.Add(block);
                }
            }

            for (int n = 0; n < _removed.Count; n++)
            {
                Block block = _removed[n];
                _blocks.Remove(block.Key);
                _changed.Add(block.Key);
                Array.Clear(block.Counts, 0, block.Counts.Length);
                block.NonZero = 0;
                _pool.Push(block);
            }

            _removed.Clear();
            _cachedKey = -1;
        }

        void Add(int x, int y, int z, int delta)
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
                if (delta < 0)
                {
                    // Rien à vider dans un bloc qui n'existe pas.
                    return;
                }

                block = _pool.Count > 0 ? _pool.Pop() : new Block(_layout.Volume);
                block.Key = key;
                _blocks.Add(key, block);
                _cachedBlock = block;
            }

            // Somme bornée à ±MaxDelta : pas de débordement, même si une grille d'échantillons
            // de plusieurs dizaines de milliers de points vise un seul voxel.
            int index = _layout.Local(x, y, z);
            int sum = block.Deltas[index] + delta;
            if (sum <= MaxDelta && sum >= -MaxDelta)
            {
                block.Deltas[index] = (short)sum;
            }

            if (!block.Touched)
            {
                block.Touched = true;
                _touched.Add(block);
            }
        }

        bool Apply(Block block)
        {
            short[] deltas = block.Deltas;
            byte[] counts = block.Counts;
            int max = _settings.CounterMax;
            bool changed = false;
            for (int i = 0; i < deltas.Length; i++)
            {
                int delta = deltas[i];
                if (delta == 0)
                {
                    continue;
                }

                deltas[i] = 0;
                int before = counts[i];
                int after = Math.Min(max, Math.Max(0, before + delta));
                if (after != before)
                {
                    counts[i] = (byte)after;
                    block.NonZero += (after != 0 ? 1 : 0) - (before != 0 ? 1 : 0);
                    changed = true;
                }
            }

            return changed;
        }

        sealed class Block
        {
            public readonly byte[] Counts;
            public readonly short[] Deltas;
            public long Key;
            public int NonZero;
            public bool Touched;

            public Block(int volume)
            {
                Counts = new byte[volume];
                Deltas = new short[volume];
            }
        }
    }
}
