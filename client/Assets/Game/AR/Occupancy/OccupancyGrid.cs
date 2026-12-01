using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <summary>
    /// Grille d'occupation creuse, côté écriture (annexe E) : un compteur par voxel, rangé en
    /// blocs indexés par table de hachage. Sans dépendance à Unity. Un seul thread à la fois
    /// l'utilise ; les lectures du jeu passent par l'instantané.
    /// <para>Une image marque des voxels « touché » ou « traversé », puis <see cref="Commit"/>
    /// applique les marques : un voxel change d'au plus 1 par image, et « touché » l'emporte sur
    /// « traversé ». Le résultat ne dépend donc pas de l'ordre des échantillons, et le nombre
    /// d'images pour remplir ou vider un voxel découle du seuil et du plafond.</para>
    /// </summary>
    public sealed partial class OccupancyGrid
    {
        const byte Free = 1;
        const byte Hit = 2;

        readonly OccupancySettings _settings;
        readonly VoxelLayout _layout;
        readonly Dictionary<long, Block> _blocks = new Dictionary<long, Block>();
        readonly List<Block> _touched = new List<Block>();
        readonly List<Block> _removed = new List<Block>();
        readonly HashSet<long> _changed = new HashSet<long>();
        readonly Stack<Block> _pool = new Stack<Block>();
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

        /// <summary>Compteur du voxel qui contient ce point, marques en attente non comprises.</summary>
        public int GetCount(Vector3 position)
        {
            if (!_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                return 0;
            }

            return _blocks.TryGetValue(_layout.Key(x, y, z), out Block block) ? block.Counts[_layout.Local(x, y, z)] : 0;
        }

        /// <summary>Marque « touché » le voxel qui contient ce point : une surface y est mesurée.
        /// Sans effet hors grille.</summary>
        public void MarkHit(Vector3 position)
        {
            if (_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                Mark(x, y, z, Hit);
            }
        }

        /// <summary>Marque « traversé » le voxel qui contient ce point : une mesure est passée
        /// derrière lui. Sans effet hors grille.</summary>
        public void MarkFree(Vector3 position)
        {
            if (_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                Mark(x, y, z, Free);
            }
        }

        /// <summary>Termine une image : applique les marques (+1 plafonné pour « touché », -1 avec
        /// plancher 0 pour « traversé »), puis supprime les blocs vides et ceux dont le centre est à
        /// plus du rayon de conservation du joueur.</summary>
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

        void Mark(int x, int y, int z, byte mark)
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
                if (mark != Hit)
                {
                    // Rien à vider dans un bloc qui n'existe pas.
                    return;
                }

                block = _pool.Count > 0 ? _pool.Pop() : new Block(_layout.Volume);
                block.Key = key;
                _blocks.Add(key, block);
                _cachedBlock = block;
            }

            int index = _layout.Local(x, y, z);
            if (block.Marks[index] < mark)
            {
                block.Marks[index] = mark;
            }

            if (!block.Touched)
            {
                block.Touched = true;
                _touched.Add(block);
            }
        }

        bool Apply(Block block)
        {
            byte[] marks = block.Marks;
            byte[] counts = block.Counts;
            bool changed = false;
            for (int start = 0; start < marks.Length; start += 8)
            {
                if (BitConverter.ToUInt64(marks, start) == 0UL)
                {
                    continue;
                }

                for (int i = start; i < start + 8; i++)
                {
                    byte mark = marks[i];
                    byte count = counts[i];
                    marks[i] = 0;
                    if (mark == Hit && count < _settings.CounterMax)
                    {
                        counts[i] = (byte)(count + 1);
                        block.NonZero += count == 0 ? 1 : 0;
                        changed = true;
                    }
                    else if (mark == Free && count > 0)
                    {
                        counts[i] = (byte)(count - 1);
                        block.NonZero -= count == 1 ? 1 : 0;
                        changed = true;
                    }
                }
            }

            return changed;
        }

        sealed class Block
        {
            public readonly byte[] Counts;
            public readonly byte[] Marks;
            public long Key;
            public int NonZero;
            public bool Touched;

            public Block(int volume)
            {
                Counts = new byte[volume];
                Marks = new byte[volume];
            }
        }
    }
}
