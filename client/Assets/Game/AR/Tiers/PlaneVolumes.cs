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
    /// (<see cref="BlockLookups"/>).</para>
    /// Sans Unity ; un seul thread à la fois, celui de la grille.
    /// </summary>
    public sealed class PlaneVolumes
    {
        readonly PlaneVoxelizer _voxelizer;
        readonly VoxelLayout _layout;
        readonly Dictionary<long, Owners> _owners = new Dictionary<long, Owners>();
        readonly Stack<Owners> _ownersPool = new Stack<Owners>();
        readonly List<Entry> _entries = new List<Entry>();
        readonly Stack<Entry> _pool = new Stack<Entry>();
        long _ownersKey = -1;
        Owners _ownersBlock;
        int _voxelCount;

        /// <param name="voxelizer">Règles de voxélisation.</param>
        /// <param name="settings">Réglages de la grille alimentée ; <c>null</c> pour l'annexe E.</param>
        public PlaneVolumes(PlaneVoxelizer voxelizer, OccupancySettings settings = null)
        {
            _voxelizer = voxelizer ?? throw new ArgumentNullException(nameof(voxelizer));
            _layout = new VoxelLayout((settings ?? new OccupancySettings()).ValidatedCopy());
        }

        /// <summary>Plans voxélisés par la dernière mise à jour.</summary>
        public int Recomputed { get; private set; }

        /// <summary>Colonnes et voxels examinés par la dernière mise à jour.</summary>
        public long Visited => _voxelizer.Visited;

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
            _voxelizer.ResetVisited();
            for (int n = 0; n < _entries.Count; n++)
            {
                _entries[n].Seen = false;
            }

            for (int n = 0; vertical != null && n < vertical.Count; n++)
            {
                VerticalPlane plane = vertical[n];
                if (!Mark(plane.Boundary, default, 0))
                {
                    Entry entry = Rent(plane.Boundary, default, 0);
                    _voxelizer.AddWall(plane, camera, entry.Voxels);
                    Own(entry, grid);
                }
            }

            bool known = _voxelizer.TryFloor(horizontal, camera, out floor);
            int layer = known ? _voxelizer.FloorLayer(floor) : 0;
            for (int n = 0; known && horizontal != null && n < horizontal.Count; n++)
            {
                HorizontalPlane plane = horizontal[n];
                if (_voxelizer.IsVolume(plane, floor) && !Mark(plane.Boundary, plane, layer))
                {
                    Entry entry = Rent(plane.Boundary, plane, layer);
                    _voxelizer.AddColumn(plane, floor, camera, entry.Voxels);
                    Own(entry, grid);
                }
            }

            for (int n = _entries.Count - 1; n >= 0; n--)
            {
                Entry entry = _entries[n];
                if (!entry.Seen)
                {
                    Disown(entry, grid);
                    _entries[n] = _entries[_entries.Count - 1];
                    _entries.RemoveAt(_entries.Count - 1);
                    Return(entry);
                }
            }

            return known;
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
