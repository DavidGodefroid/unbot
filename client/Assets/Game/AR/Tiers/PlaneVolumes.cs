using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;

namespace Game.AR.Tiers
{
    /// <summary>
    /// Grille du niveau C tenue à jour plan par plan (annexe E, « Niveau C ») : seuls les plans
    /// nouveaux ou changés sont voxélisés (<see cref="PlaneVoxelizer"/>), seuls leurs voxels sont
    /// écrits dans la grille, et seuls les blocs touchés seront publiés. Un voxel rempli par
    /// plusieurs plans reste plein tant que l'un d'eux le remplit.
    /// <para>Un plan est reconnu d'une mise à jour à l'autre par son tableau de sommets :
    /// <c>PlaneSource</c> en alloue un nouveau à chaque changement du plan et garde l'ancien sinon.
    /// Un plan horizontal sans contour est reconnu par ses valeurs. Un volume posé au sol est
    /// recalculé si la couche de voxels du sol change. Le rayon de conservation est appliqué au
    /// calcul de chaque plan, avec la caméra de ce moment-là.</para>
    /// <para>Coût (spec, section 4 : 4 ms par image) : le nombre de plans par voxel est rangé par
    /// bloc de la grille, et le bloc courant reste en cache, côté propriétaires comme côté grille
    /// (<see cref="BlockLookups"/>) ; <see cref="OperationBudget"/> étale un gros calcul sur
    /// plusieurs mises à jour, retrait des anciens volumes compris.</para>
    /// <para>Retrait en deux temps (issue #531) : un ancien volume est rendu (un voxel sans plus
    /// aucun plan passe « en attente » et reste plein), volume par volume, sans rien retirer de la
    /// grille ; les voxels en attente ne sont vidés qu'à la mise à jour complète. Sans budget
    /// (mise à jour forcée comprise), le rendu passe avant les plans, qui reprennent les listes
    /// rendues : rien n'est alloué une fois les réserves à la taille de la scène.</para>
    /// Sans Unity ; un seul thread à la fois, celui de la grille.
    /// </summary>
    public sealed class PlaneVolumes
    {
        /// <summary>Au-delà de ce nombre de mises à jour incomplètes de suite, la suivante (la
        /// 9ᵉ) va au bout sans budget : les volumes remplacés ne s'accumulent pas. Son coût n'est
        /// pas borné par le budget (docs/device-tests/M3.md, « mise à jour forcée »).</summary>
        public const int MaxIncompleteUpdates = 8;

        /// <summary>Nombre de plans d'un voxel sans plan mais encore plein dans la grille.</summary>
        const ushort Pending = ushort.MaxValue;

        readonly PlaneVoxelizer _voxelizer;
        readonly VoxelLayout _layout;
        readonly Dictionary<long, Owners> _owners = new Dictionary<long, Owners>();
        readonly Stack<Owners> _ownersPool = new Stack<Owners>();
        readonly List<Entry> _entries = new List<Entry>();
        readonly List<Entry> _pool = new List<Entry>();
        readonly List<int> _todo = new List<int>();
        readonly List<VoxelIndex> _scratch = new List<VoxelIndex>();
        long _ownersKey = -1;
        Owners _ownersBlock;
        Owners _pendingBlocks;
        int _created;
        int _unseen;
        int _voxelCount;
        long _pending;
        int _cursor;
        int _incomplete;
        long _removedOperations;
        bool _rebuilding;
        bool _fit;

        /// <param name="voxelizer">Règles de voxélisation.</param>
        /// <param name="settings">Réglages de la grille alimentée ; <c>null</c> pour l'annexe E.</param>
        public PlaneVolumes(PlaneVoxelizer voxelizer, OccupancySettings settings = null)
        {
            _voxelizer = voxelizer ?? throw new ArgumentNullException(nameof(voxelizer));
            _layout = new VoxelLayout((settings ?? new OccupancySettings()).ValidatedCopy());
        }

        /// <summary>Budget d'une mise à jour, en opérations (<see cref="Visited"/>) ; 0 (défaut) :
        /// aucun. Une fois le budget atteint, les plans nouveaux ou changés qui restent attendent la
        /// mise à jour suivante, qui commence par eux : le calcul est étalé sur plusieurs images.
        /// Tant qu'une mise à jour est incomplète, aucun volume n'est retiré : un mur remplacé reste
        /// dans la grille jusqu'à ce que tous les plans aient leur volume. Le retrait des anciens
        /// volumes compte aussi, volume par volume : ceux qui tiennent dans ce qui reste du budget
        /// après les plans calculés sont rendus, les autres le sont tous ensemble par la mise à
        /// jour suivante qui n'a plus de plan à calculer. Les voxels restés sans plan sont vidés
        /// une fois tout calculé et tout rendu, dans ce qui reste du budget, sinon par la mise à
        /// jour suivante. Un plan n'est jamais coupé : une mise à jour dépasse le budget d'au plus
        /// un plan, sauf celle qui rend le reste des anciens volumes et la mise à jour forcée
        /// (<see cref="MaxIncompleteUpdates"/>).</summary>
        public long OperationBudget { get; set; }

        /// <summary>Faux si la dernière mise à jour a laissé des plans à calculer : il faut en
        /// relancer une, même sans changement des plans.</summary>
        public bool Complete { get; private set; } = true;

        /// <summary>Faux tant que la grille, repartie de zéro (<see cref="Clear"/>), n'a pas
        /// reçu tous les volumes : à ne pas publier, sans quoi l'instantané perdrait les volumes
        /// pas encore recalculés. Vrai sinon, même pendant une mise à jour étalée, qui ne retire
        /// rien avant d'être complète.</summary>
        public bool ReadyToPublish => Complete || !_rebuilding;

        /// <summary>Plans voxélisés par la dernière mise à jour.</summary>
        public int Recomputed { get; private set; }

        /// <summary>Opérations de la dernière mise à jour : colonnes et voxels examinés par le
        /// voxéliseur, plus un par voxel d'ancien volume rendu (vidage final non compté).</summary>
        public long Visited => _voxelizer.Visited + _removedOperations;

        /// <summary>Recherches dans la table des propriétaires pendant la dernière mise à jour :
        /// une par changement de bloc de la grille, pas une par voxel.</summary>
        public long BlockLookups { get; private set; }

        /// <summary>Plans qui remplissent la grille.</summary>
        public int PlaneCount => _entries.Count;

        /// <summary>Voxels pleins.</summary>
        public int VoxelCount => _voxelCount;

        /// <summary>Oublie tous les plans sans toucher à la grille, que l'appelant vide lui-même
        /// (<see cref="OccupancyGrid.ReplaceAll"/>).</summary>
        public void Clear()
        {
            for (int n = 0; n < _entries.Count; n++)
            {
                Return(_entries[n]);
            }

            _entries.Clear();
            foreach (Owners block in _owners.Values)
            {
                Array.Clear(block.Counts, 0, block.Counts.Length);
                Recycle(block);
            }

            _owners.Clear();
            _ownersKey = -1;
            _ownersBlock = null;
            _pendingBlocks = null;
            _pending = 0;
            _unseen = 0;
            _voxelCount = 0;
            _cursor = 0;
            _incomplete = 0;
            Complete = true;
            _rebuilding = true;
        }

        /// <summary>Met la grille à jour d'après la liste complète des plans connus.</summary>
        /// <returns>Vrai si le sol est connu (les plans horizontaux comptent alors).</returns>
        public bool Update(
            IReadOnlyList<VerticalPlane> vertical,
            IReadOnlyList<HorizontalPlane> horizontal,
            Vector3 camera,
            OccupancyGrid grid,
            out float floor)
        {
            if (grid == null)
            {
                throw new ArgumentNullException(nameof(grid));
            }

            Recomputed = 0;
            BlockLookups = 0;
            _removedOperations = 0;
            _voxelizer.ResetVisited();
            for (int n = 0; n < _entries.Count; n++)
            {
                _entries[n].Seen = false;
            }

            bool known = _voxelizer.TryFloor(horizontal, camera, out floor);
            int layer = known ? _voxelizer.FloorLayer(floor) : 0;
            int walls = vertical != null ? vertical.Count : 0;
            int count = walls + (known && horizontal != null ? horizontal.Count : 0);
            bool limited = OperationBudget > 0 && _incomplete < MaxIncompleteUpdates;

            // Plans déjà connus marqués vus, les autres en file à partir de celui où la mise à
            // jour précédente s'est arrêtée : aucun n'attend sans fin derrière des plans qui
            // changent à chaque image.
            _todo.Clear();
            for (int k = 0; k < count; k++)
            {
                int n = (_cursor + k) % count;
                bool seen = n < walls
                    ? Mark(vertical[n].Boundary, default, 0)
                    : !_voxelizer.IsVolume(horizontal[n - walls], floor) || Mark(horizontal[n - walls].Boundary, horizontal[n - walls], layer);
                if (!seen)
                {
                    _todo.Add(n);
                }
            }

            _unseen = 0;
            for (int n = 0; n < _entries.Count; n++)
            {
                _unseen += _entries[n].Seen ? 0 : 1;
            }

            // Sans budget (complète), réserve trop courte : anciens volumes rendus d'abord, pour
            // que leurs listes resservent.
            _fit = !limited && _pool.Count < _todo.Count;
            if (_fit)
            {
                Release(long.MaxValue);
            }

            int next = -1;
            for (int t = 0; t < _todo.Count; t++)
            {
                int n = _todo[t];
                if (limited && Visited >= OperationBudget)
                {
                    next = n;
                    break;
                }

                _scratch.Clear();
                if (n < walls)
                {
                    VerticalPlane plane = vertical[n];
                    _voxelizer.AddWall(plane, camera, _scratch);
                    Own(Rent(plane.Boundary, default, 0), grid);
                }
                else
                {
                    HorizontalPlane plane = horizontal[n - walls];
                    _voxelizer.AddColumn(plane, floor, camera, _scratch);
                    Own(Rent(plane.Boundary, plane, layer), grid);
                }
            }

            // Avec budget : ceux qui tiennent dans le reste ; sans plan calculé, tous ensemble.
            Release(limited && Recomputed > 0 ? OperationBudget : long.MaxValue);

            // Vidage des voxels restés sans plan : seulement une fois tout calculé et tout rendu.
            // S'il ne tient pas dans ce qui reste du budget, il ouvre la mise à jour suivante.
            bool deferred = limited && _pending > 0 && Recomputed > 0 && Visited + _pending > OperationBudget;
            Complete = next < 0 && _unseen == 0 && !deferred;
            _cursor = next < 0 ? 0 : next;
            _incomplete = Complete ? 0 : _incomplete + 1;
            _rebuilding &= !Complete;
            if (Complete)
            {
                Empty(grid);
            }

            return known;
        }

        /// <summary>Rend, du dernier au premier, les anciens volumes qui tiennent entiers sous
        /// <paramref name="limit"/> opérations.</summary>
        void Release(long limit)
        {
            for (int n = _entries.Count - 1; n >= 0 && _unseen > 0; n--)
            {
                Entry entry = _entries[n];
                if (entry.Seen || Visited + entry.Voxels.Count > limit)
                {
                    continue;
                }

                _removedOperations += entry.Voxels.Count;
                Disown(entry);
                _entries[n] = _entries[_entries.Count - 1];
                _entries.RemoveAt(_entries.Count - 1);
                Return(entry);
                _unseen--;
            }
        }

        /// <summary>Marque vu le plan déjà connu qui a ce contour (ou ces valeurs, sans contour) et
        /// cette couche de sol.</summary>
        bool Mark(object boundary, in HorizontalPlane values, int layer)
        {
            for (int n = 0; n < _entries.Count; n++)
            {
                Entry entry = _entries[n];
                bool same = boundary != null
                    ? ReferenceEquals(entry.Boundary, boundary)
                    : entry.Boundary == null && SameValues(entry.Values, values);
                if (same && entry.Layer == layer && !entry.Seen)
                {
                    entry.Seen = true;
                    return true;
                }
            }

            return false;
        }

        static bool SameValues(in HorizontalPlane a, in HorizontalPlane b)
        {
            return a.Height == b.Height && a.MinX == b.MinX && a.MinZ == b.MinZ && a.MaxX == b.MaxX && a.MaxZ == b.MaxZ;
        }

        /// <summary>Volume du plan qui vient d'être voxélisé dans <c>_scratch</c>, recopié dans la
        /// dernière liste rendue ; après un rendu en tête de mise à jour, dans la plus petite qui le
        /// contient (sinon la plus grande), pour que les listes gardent leur taille.</summary>
        Entry Rent(object boundary, in HorizontalPlane values, int layer)
        {
            int need = _scratch.Count, best = _fit ? -1 : _pool.Count - 1;
            for (int n = 0; _fit && n < _pool.Count; n++)
            {
                int capacity = _pool[n].Voxels.Capacity, current = best < 0 ? 0 : _pool[best].Voxels.Capacity;
                best = best < 0 || (capacity >= need ? current < need || capacity < current : current < need && capacity > current) ? n : best;
            }

            // Seule allocation : un plan de plus que jamais ; la réserve pourra tous les reprendre.
            Entry entry = best >= 0 ? _pool[best] : new Entry();
            if (best >= 0)
            {
                _pool[best] = _pool[_pool.Count - 1];
                _pool.RemoveAt(_pool.Count - 1);
            }
            else if (_pool.Capacity < ++_created)
            {
                _pool.Capacity = 2 * _created;
            }

            (entry.Boundary, entry.Values, entry.Layer, entry.Seen) = (boundary, values, layer, true);
            entry.Voxels.Clear();
            entry.Voxels.AddRange(_scratch);
            _entries.Add(entry);
            Recomputed++;
            return entry;
        }

        void Return(Entry entry)
        {
            entry.Boundary = null;
            entry.Voxels.Clear();
            _pool.Add(entry);
        }

        void Recycle(Owners block)
        {
            (block.NonZero, block.Waiting, block.NextPending, block.Listed) = (0, 0, null, false);
            _ownersPool.Push(block);
        }

        void Own(Entry entry, OccupancyGrid grid)
        {
            List<VoxelIndex> voxels = entry.Voxels;
            for (int n = 0; n < voxels.Count; n++)
            {
                (int x, int y, int z) = (voxels[n].X, voxels[n].Y, voxels[n].Z);
                if (!InGrid(x, y, z))
                {
                    continue;
                }

                Owners block = Block(_layout.Key(x, y, z), true);
                int index = _layout.Local(x, y, z);
                int owners = block.Counts[index];
                if (owners == Pending)
                {
                    // Voxel d'un volume rendu, encore plein : il retrouve un plan.
                    block.Counts[index] = 1;
                    block.Waiting--;
                    _pending--;
                    continue;
                }

                if (owners == Pending - 1)
                {
                    throw new InvalidOperationException("Trop de plans dans un même voxel.");
                }

                block.Counts[index] = (ushort)(owners + 1);
                if (owners == 0)
                {
                    block.NonZero++;
                    _voxelCount++;
                    grid.SetFull(x, y, z, true);
                }
            }
        }

        /// <summary>Retire un plan à chaque voxel du volume, sans toucher à la grille : un voxel qui
        /// n'en a plus passe en attente (<see cref="Empty"/>).</summary>
        void Disown(Entry entry)
        {
            List<VoxelIndex> voxels = entry.Voxels;
            for (int n = 0; n < voxels.Count; n++)
            {
                (int x, int y, int z) = (voxels[n].X, voxels[n].Y, voxels[n].Z);
                if (!InGrid(x, y, z))
                {
                    continue;
                }

                Owners block = Block(_layout.Key(x, y, z), false);
                int index = _layout.Local(x, y, z);
                if (block == null || block.Counts[index] == 0)
                {
                    continue;
                }

                if (--block.Counts[index] == 0)
                {
                    block.Counts[index] = Pending;
                    _pending++;
                    block.Waiting++;
                    if (!block.Listed)
                    {
                        (block.Listed, block.NextPending, _pendingBlocks) = (true, _pendingBlocks, block);
                    }
                }
            }
        }

        /// <summary>Vide dans la grille les voxels restés en attente, bloc par bloc ; un bloc sans
        /// plus aucun voxel est rendu.</summary>
        void Empty(OccupancyGrid grid)
        {
            int size = _layout.BlockSize;
            for (Owners block = _pendingBlocks, after; block != null; block = after)
            {
                (after, block.NextPending, block.Listed) = (block.NextPending, null, false);
                VoxelIndex origin = _layout.BlockOrigin(block.Key);
                for (int index = 0; block.Waiting > 0 && index < block.Counts.Length; index++)
                {
                    if (block.Counts[index] == Pending)
                    {
                        block.Counts[index] = 0;
                        block.Waiting--;
                        block.NonZero--;
                        _voxelCount--;
                        int x = origin.X + (index % size);
                        int z = origin.Z + (index / size % size);
                        int y = origin.Y + (index / size / size);
                        grid.SetFull(x, y, z, false);
                    }
                }

                if (block.NonZero == 0)
                {
                    _owners.Remove(block.Key);
                    Recycle(block);
                }
            }

            _pendingBlocks = null;
            _pending = 0;
            _ownersKey = -1;
            _ownersBlock = null;
        }

        /// <summary>Même domaine que <see cref="VoxelLayout.TryVoxel"/> : hors de lui, un voxel
        /// est ignoré, comme un point hors grille par la grille.</summary>
        bool InGrid(int x, int y, int z)
        {
            int limit = _layout.IndexLimit;
            return x > -limit && x < limit && y > -limit && y < limit && z > -limit && z < limit;
        }

        /// <summary>Nombres de plans du bloc de la grille désigné par <paramref name="key"/>, créés
        /// si <paramref name="create"/> ; le dernier bloc servi reste en cache.</summary>
        Owners Block(long key, bool create)
        {
            if (key == _ownersKey && (_ownersBlock != null || !create))
            {
                return _ownersBlock;
            }

            BlockLookups++;
            if (!_owners.TryGetValue(key, out Owners block) && create)
            {
                block = _ownersPool.Count > 0 ? _ownersPool.Pop() : new Owners(_layout.Volume);
                block.Key = key;
                _owners.Add(key, block);
            }

            _ownersKey = key;
            _ownersBlock = block;
            return block;
        }

        /// <summary>Nombre de plans qui remplissent chaque voxel d'un bloc de la grille.</summary>
        sealed class Owners
        {
            public readonly ushort[] Counts;
            public long Key;
            public int NonZero;
            public int Waiting;
            public Owners NextPending;
            public bool Listed;

            public Owners(int volume)
            {
                Counts = new ushort[volume];
            }
        }

        sealed class Entry
        {
            public readonly List<VoxelIndex> Voxels = new List<VoxelIndex>();
            public object Boundary;
            public HorizontalPlane Values;
            public int Layer;
            public bool Seen;
        }
    }
}
