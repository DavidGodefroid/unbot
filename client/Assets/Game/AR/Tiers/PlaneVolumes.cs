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
    /// Sans Unity ; un seul thread à la fois, celui de la grille.
    /// </summary>
    public sealed class PlaneVolumes
    {
        readonly PlaneVoxelizer _voxelizer;
        readonly float _voxel;
        readonly Dictionary<long, int> _owners = new Dictionary<long, int>();
        readonly List<Entry> _entries = new List<Entry>();
        readonly Stack<Entry> _pool = new Stack<Entry>();

        /// <param name="voxelizer">Règles de voxélisation.</param>
        /// <param name="settings">Réglages de la grille alimentée ; <c>null</c> pour l'annexe E.</param>
        public PlaneVolumes(PlaneVoxelizer voxelizer, OccupancySettings settings = null)
        {
            _voxelizer = voxelizer ?? throw new ArgumentNullException(nameof(voxelizer));
            _voxel = (settings ?? new OccupancySettings()).ValidatedCopy().VoxelSize;
        }

        /// <summary>Plans voxélisés par la dernière mise à jour.</summary>
        public int Recomputed { get; private set; }

        /// <summary>Colonnes et voxels examinés par la dernière mise à jour.</summary>
        public long Visited => _voxelizer.Visited;

        /// <summary>Plans qui remplissent la grille.</summary>
        public int PlaneCount => _entries.Count;

        /// <summary>Voxels pleins.</summary>
        public int VoxelCount => _owners.Count;

        /// <summary>Oublie tous les plans sans toucher à la grille, que l'appelant vide lui-même
        /// (<see cref="OccupancyGrid.ReplaceAll"/>).</summary>
        public void Clear()
        {
            for (int n = 0; n < _entries.Count; n++)
            {
                Return(_entries[n]);
            }

            _entries.Clear();
            _owners.Clear();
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
                    _voxelizer.AddWall(plane, camera, entry.Points);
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
                    _voxelizer.AddColumn(plane, floor, camera, entry.Points);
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
            entry.Points.Clear();
            _entries.Add(entry);
            Recomputed++;
            return entry;
        }

        void Return(Entry entry)
        {
            entry.Boundary = null;
            entry.Points.Clear();
            _pool.Push(entry);
        }

        void Own(Entry entry, OccupancyGrid grid)
        {
            List<Vector3> points = entry.Points;
            for (int n = 0; n < points.Count; n++)
            {
                long key = Key(points[n]);
                _owners.TryGetValue(key, out int owners);
                _owners[key] = owners + 1;
                if (owners == 0)
                {
                    grid.SetFull(points[n], true);
                }
            }
        }

        void Disown(Entry entry, OccupancyGrid grid)
        {
            List<Vector3> points = entry.Points;
            for (int n = 0; n < points.Count; n++)
            {
                long key = Key(points[n]);
                if (!_owners.TryGetValue(key, out int owners))
                {
                    continue;
                }

                if (owners > 1)
                {
                    _owners[key] = owners - 1;
                }
                else
                {
                    _owners.Remove(key);
                    grid.SetFull(points[n], false);
                }
            }
        }

        /// <summary>Clé d'un voxel à partir de son centre, 21 bits par axe.</summary>
        long Key(Vector3 center)
        {
            const long Mask = (1L << 21) - 1;
            long x = (long)MathF.Floor(center.X / _voxel) & Mask;
            long y = (long)MathF.Floor(center.Y / _voxel) & Mask;
            long z = (long)MathF.Floor(center.Z / _voxel) & Mask;
            return (x << 42) | (y << 21) | z;
        }

        sealed class Entry
        {
            public readonly List<Vector3> Points = new List<Vector3>();
            public object Boundary;
            public HorizontalPlane Values;
            public int Layer;
            public bool Seen;
        }
    }
}
