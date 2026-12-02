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
    /// Sans Unity ; un seul thread à la fois, celui de la grille.
    /// </summary>
    public sealed class PlaneVolumes
    {
        /// <summary>Au-delà de ce nombre de mises à jour incomplètes de suite, la suivante (la
        /// 9ᵉ) va au bout sans budget : les volumes remplacés ne s'accumulent pas. Son coût n'est
        /// pas borné par le budget (docs/device-tests/M3.md, « mise à jour forcée »).</summary>
        public const int MaxIncompleteUpdates = 8;

        readonly PlaneVoxelizer _voxelizer;
        readonly VoxelLayout _layout;
        readonly Dictionary<long, Owners> _owners = new Dictionary<long, Owners>();
        readonly Stack<Owners> _ownersPool = new Stack<Owners>();
        readonly List<Entry> _entries = new List<Entry>();
        readonly Stack<Entry> _pool = new Stack<Entry>();
        long _ownersKey = -1;
        Owners _ownersBlock;
        int _voxelCount;
        int _cursor;
        int _incomplete;
        long _removedOperations;
        bool _rebuilding;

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
        /// volumes compte aussi : s'il ne tient pas dans ce qui reste du budget après les plans
        /// calculés, il attend la mise à jour suivante, dont il est alors la première opération.
        /// Ni un plan ni le retrait ne sont coupés : une mise à jour dépasse le budget d'au plus
        /// une de ces deux unités, sauf la mise à jour forcée (<see cref="MaxIncompleteUpdates"/>).</summary>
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
        /// voxéliseur, plus un par voxel d'ancien volume retiré.</summary>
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
                block.NonZero = 0;
                _ownersPool.Push(block);
            }

            _owners.Clear();
            _ownersKey = -1;
            _ownersBlock = null;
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
            int next = -1;
            for (int k = 0; k < count; k++)
            {
                // Les plans sont parcourus à partir de celui où la mise à jour précédente s'est
                // arrêtée : aucun n'attend sans fin derrière des plans qui changent à chaque image.
                int n = (_cursor + k) % count;
                if (n < walls)
                {
                    VerticalPlane plane = vertical[n];
                    if (!Mark(plane.Boundary, default, 0) && !OverBudget(limited, n, ref next))
                    {
                        Entry entry = Rent(plane.Boundary, default, 0);
                        _voxelizer.AddWall(plane, camera, entry.Voxels);
                        Own(entry, grid);
                    }
                }
                else
                {
                    HorizontalPlane plane = horizontal[n - walls];
                    if (_voxelizer.IsVolume(plane, floor) && !Mark(plane.Boundary, plane, layer) && !OverBudget(limited, n, ref next))
                    {
                        Entry entry = Rent(plane.Boundary, plane, layer);
                        _voxelizer.AddColumn(plane, floor, camera, entry.Voxels);
                        Own(entry, grid);
                    }
                }
            }

            // Le retrait des volumes qui ne sont plus dans la liste compte dans le budget : s'il
            // n'y tient pas après les plans calculés, il ouvre la mise à jour suivante.
            long removal = next < 0 ? Unseen() : 0;
            bool deferred = limited && removal > 0 && _voxelizer.Visited > 0 && _voxelizer.Visited + removal > OperationBudget;
            Complete = next < 0 && !deferred;
            _cursor = next < 0 ? 0 : next;
            _incomplete = Complete ? 0 : _incomplete + 1;
            _rebuilding &= !Complete;
            for (int n = _entries.Count - 1; Complete && n >= 0; n--)
            {
                Entry entry = _entries[n];
                if (!entry.Seen)
                {
                    _removedOperations += entry.Voxels.Count;
                    Disown(entry, grid);
                    _entries[n] = _entries[_entries.Count - 1];
                    _entries.RemoveAt(_entries.Count - 1);
                    Return(entry);
                }
            }

            return known;
        }

        /// <summary>Voxels des volumes qui ne sont plus dans la liste : coût de leur retrait.</summary>
        long Unseen()
        {
            long voxels = 0;
            for (int n = 0; n < _entries.Count; n++)
            {
                voxels += _entries[n].Seen ? 0 : _entries[n].Voxels.Count;
            }

            return voxels;
        }

        /// <summary>Vrai si le budget est atteint : le plan <paramref name="n"/> attend, et la
        /// mise à jour suivante commencera par le premier plan laissé ainsi.</summary>
        bool OverBudget(bool limited, int n, ref int next)
        {
            if (!limited || Visited < OperationBudget)
            {
                return false;
            }

            if (next < 0)
            {
                next = n;
            }

            return true;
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

        Entry Rent(object boundary, in HorizontalPlane values, int layer)
        {
            Entry entry = _pool.Count > 0 ? _pool.Pop() : new Entry();
            (entry.Boundary, entry.Values, entry.Layer, entry.Seen) = (boundary, values, layer, true);
            entry.Voxels.Clear();
            _entries.Add(entry);
            Recomputed++;
            return entry;
        }

        void Return(Entry entry)
        {
            entry.Boundary = null;
            entry.Voxels.Clear();
            _pool.Push(entry);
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
                if (owners == ushort.MaxValue)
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

        void Disown(Entry entry, OccupancyGrid grid)
        {
            List<VoxelIndex> voxels = entry.Voxels;
            for (int n = 0; n < voxels.Count; n++)
            {
                (int x, int y, int z) = (voxels[n].X, voxels[n].Y, voxels[n].Z);
                if (!InGrid(x, y, z))
                {
                    continue;
                }

                long key = _layout.Key(x, y, z);
                Owners block = Block(key, false);
                int index = _layout.Local(x, y, z);
                if (block == null || block.Counts[index] == 0)
                {
                    continue;
                }

                if (--block.Counts[index] == 0)
                {
                    block.NonZero--;
                    _voxelCount--;
                    grid.SetFull(x, y, z, false);
                    if (block.NonZero == 0)
                    {
                        _owners.Remove(key);
                        _ownersPool.Push(block);
                        _ownersBlock = null;
                    }
                }
            }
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
            public int NonZero;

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
