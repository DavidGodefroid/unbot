using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <summary>
    /// Grille d'occupation creuse, côté écriture (annexe E) : un compteur par voxel, rangé en
    /// blocs indexés par table de hachage. Sans dépendance à Unity. Un seul thread à la fois
    /// l'utilise ; les lectures du jeu passent par l'instantané.
    /// <para>Annexe E : chaque mesure retenue ajoute 1 au voxel touché, chaque rayon retire 1 à
    /// chaque voxel qu'il traverse. Pour que le résultat ne dépende pas de l'ordre des
    /// échantillons d'une image, les touchés et les traversées sont d'abord cumulés par voxel,
    /// puis <see cref="Commit"/> applique leur somme, bornée entre 0 et le plafond. Sauf en
    /// lecture littérale (<see cref="IntegrationRule.Literal"/>), un voxel touché pendant
    /// l'image ignore ses traversées de la même image : une surface y est mesurée, les rayons
    /// qui le traversent ne sont passés que par sa partie libre.</para>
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
        const int MaxMarks = short.MaxValue;
        const int HitMark = 1 << 16;
        const int FreeMark = 1;
        const int FreeMask = HitMark - 1;

        long _cachedKey = -1;
        Block _cachedBlock;

        /// <summary>Dernière clé ajoutée à <c>_changed</c> par <c>SetFull</c> depuis qu'il a été
        /// vidé ; -1 sinon. Toute vidange de <c>_changed</c> la remet à -1.</summary>
        long _changedKey = -1;

        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut (annexe E, règle d'intégration de l'ADR 0004).</param>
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
                Add(x, y, z, HitMark);
            }
        }

        /// <summary>Ajoute une mesure « traversé » au voxel qui contient ce point : un rayon est
        /// passé derrière lui (-1 au prochain <see cref="Commit"/>, sauf si le voxel est aussi touché
        /// et que la règle n'est pas littérale). Sans effet hors grille.</summary>
        public void MarkFree(Vector3 position)
        {
            if (_layout.TryVoxel(position, out int x, out int y, out int z))
            {
                Add(x, y, z, FreeMark);
            }
        }

        /// <summary>Termine une image : ajoute à chaque compteur ses touchés moins ses traversées
        /// (aucune traversée pour un voxel touché, hors lecture littérale), le tout borné entre 0
        /// et le plafond, puis supprime les blocs vides et ceux dont le centre est à plus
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

        /// <summary>Jette les mesures de l'image en cours sans rien appliquer, par exemple après
        /// une intégration interrompue par une exception : les compteurs, l'instantané et les
        /// blocs à publier restent ceux de la dernière image terminée par <see cref="Commit"/>.</summary>
        public void DiscardPending()
        {
            for (int n = 0; n < _touched.Count; n++)
            {
                Block block = _touched[n];
                block.Touched = false;
                Array.Clear(block.Marks, 0, block.Marks.Length);
                if (block.NonZero == 0)
                {
                    // Bloc créé par une mesure de cette image : Commit l'aurait gardé, rien ne
                    // l'a encore publié.
                    _blocks.Remove(block.Key);
                    _pool.Push(block);
                }
            }

            _touched.Clear();
            _hitPairCount = 0;
            _cachedKey = -1;
            _cachedBlock = null;
        }

        /// <summary>
        /// Jette la grille de travail et repart de l'instantané : compteurs, blocs et mesures en
        /// attente redeviennent ceux de la dernière publication. À appeler quand une intégration
        /// a échoué, peut-être au milieu de <see cref="Commit"/> : des compteurs à moitié
        /// modifiés ne sont ainsi jamais publiés. Les images terminées mais pas encore publiées
        /// sont perdues ; <c>OccupancyGridRunner</c> publie après chaque image, il n'en a pas.
        /// L'instantané n'est pas touché et <see cref="Publish"/> n'a rien à publier ensuite.
        /// </summary>
        public void ResetToSnapshot()
        {
            foreach (Block block in _blocks.Values)
            {
                Array.Clear(block.Counts, 0, block.Counts.Length);
                Array.Clear(block.Marks, 0, block.Marks.Length);
                block.NonZero = 0;
                block.Touched = false;
                _pool.Push(block);
            }

            _blocks.Clear();
            _touched.Clear();
            _removed.Clear();
            _changed.Clear();
            _changedKey = -1;
            _hitPairCount = 0;
            _cachedKey = -1;
            _cachedBlock = null;
            foreach (KeyValuePair<long, byte[]> pair in Snapshot.Blocks)
            {
                Block block = _pool.Count > 0 ? _pool.Pop() : new Block(_layout.Volume);
                block.Key = pair.Key;
                Buffer.BlockCopy(pair.Value, 0, block.Counts, 0, pair.Value.Length);
                for (int i = 0; i < block.Counts.Length; i++)
                {
                    block.NonZero += block.Counts[i] != 0 ? 1 : 0;
                }

                _blocks.Add(pair.Key, block);
            }
        }

        /// <summary>Nombre de mesures « touché » de l'image en cours pour ce voxel, et son
        /// compteur d'avant l'image.</summary>
        int Hits(int x, int y, int z, out int count)
        {
            long key = _layout.Key(x, y, z);
            if (key != _cachedKey)
            {
                _cachedKey = key;
                _blocks.TryGetValue(key, out _cachedBlock);
            }

            int index = _layout.Local(x, y, z);
            count = _cachedBlock != null ? _cachedBlock.Counts[index] : 0;
            return _cachedBlock != null ? _cachedBlock.Marks[index] >> 16 : 0;
        }

        void Add(int x, int y, int z, int mark)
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
                if (mark != HitMark)
                {
                    // Rien à vider dans un bloc qui n'existe pas.
                    return;
                }

                block = _pool.Count > 0 ? _pool.Pop() : new Block(_layout.Volume);
                block.Key = key;
                _blocks.Add(key, block);
                _cachedBlock = block;
            }

            // Touchés dans les 16 bits hauts, traversées dans les 16 bits bas, chacun plafonné à
            // MaxMarks : pas de débordement, même si une grille d'échantillons de plusieurs
            // dizaines de milliers de points vise un seul voxel.
            int index = _layout.Local(x, y, z);
            int marks = block.Marks[index];
            if (mark == -HitMark || (mark == FreeMark ? marks & FreeMask : marks >> 16) < MaxMarks)
            {
                // Retirer un touché (-HitMark) n'est demandé que pour un voxel qui en a un.
                block.Marks[index] = marks + mark;
            }

            if (!block.Touched)
            {
                block.Touched = true;
                _touched.Add(block);
            }
        }

        bool Apply(Block block)
        {
            int[] marks = block.Marks;
            byte[] counts = block.Counts;
            int max = _settings.CounterMax;
            bool hitProtects = _settings.Rule != IntegrationRule.Literal;
            bool changed = false;
            for (int i = 0; i < marks.Length; i++)
            {
                int mark = marks[i];
                if (mark == 0)
                {
                    continue;
                }

                marks[i] = 0;
                int hits = mark >> 16;
                int delta = hits > 0 && hitProtects ? hits : hits - (mark & FreeMask);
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
            public readonly int[] Marks;
            public long Key;
            public int NonZero;
            public bool Touched;

            public Block(int volume)
            {
                Counts = new byte[volume];
                Marks = new int[volume];
            }
        }
    }
}
