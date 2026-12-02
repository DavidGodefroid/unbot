using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <summary>
    /// A* vers une ZONE : la case praticable la plus proche du départ, par le chemin, parmi
    /// celles dont le centre est à <c>range</c> mètres au plus de la cible (et, si demandé,
    /// d'où la ligne vers un point est dégagée). Sert à approcher un joueur dont la propre
    /// case n'est pas praticable, et à l'Éclaireur, qui se déplace dans une tranche
    /// horizontale où une case est libre si aucun obstacle n'occupe son centre ni ses coins.
    /// Mêmes règles que <c>GridPathfinder</c> : huit voisins, coins non coupés, coûts entiers,
    /// départage fixe, tampons gardés d'un appel à l'autre.
    /// </summary>
    internal sealed class RangePathfinder
    {
        private const int Straight = 1000;
        private const int Diagonal = 1414;

        private static readonly int[] StepX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] StepZ = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private readonly int _maxExploredNodes;
        private readonly float _maxRadius;
        private IWorldGeometry _geometry = null!;
        private float _cellSize;
        private float _flightHeight;
        private bool _flying;
        private int _half;
        private int _side;
        private int _originI;
        private int _originJ;
        private int _generation;
        private int[] _cost = Array.Empty<int>();
        private int[] _parent = Array.Empty<int>();
        private int[] _seen = Array.Empty<int>();
        private int[] _closed = Array.Empty<int>();
        private int[] _passable = Array.Empty<int>();
        private long[] _heapKeys = new long[256];
        private int[] _heapCells = new int[256];
        private int _heapCount;

        public RangePathfinder(int maxExploredNodes, float maxRadius)
        {
            _maxExploredNodes = maxExploredNodes;
            _maxRadius = maxRadius;
        }

        /// <summary>Cases développées par la dernière recherche.</summary>
        public int LastExploredNodes { get; private set; }

        /// <summary>Vrai si la dernière recherche a dû se rabattre sur une case sans ligne dégagée.</summary>
        public bool LastWithoutSight { get; private set; }

        /// <summary>
        /// Écrit dans <paramref name="path"/> les centres des cases (y = 0) du départ à la case
        /// retenue. La case de départ n'a pas besoin d'être praticable.
        /// </summary>
        /// <param name="geometry">Géométrie interrogée.</param>
        /// <param name="start">Position de départ.</param>
        /// <param name="target">Centre de la zone visée.</param>
        /// <param name="range">Rayon de la zone ; nul : la case qui contient <paramref name="target"/>.</param>
        /// <param name="flightHeight">Hauteur de vol, ou <c>null</c> pour un robot au sol (<c>IsWalkable</c>).</param>
        /// <param name="sightHeight">Hauteur du canon au-dessus du sol : la ligne vers
        /// <paramref name="sightTarget"/> doit être dégagée depuis la case retenue. Négatif : pas d'exigence.
        /// Sans case de ce genre, la plus proche de la zone est retenue quand même.</param>
        /// <param name="sightTarget">Point à voir, en général la caméra.</param>
        /// <param name="path">Liste vidée puis remplie.</param>
        /// <returns>Faux si aucune case de la zone n'est atteignable dans les bornes.</returns>
        public bool FindPath(
            IWorldGeometry geometry,
            Vector3 start,
            Vector3 target,
            float range,
            float? flightHeight,
            float sightHeight,
            Vector3 sightTarget,
            IList<Vector3> path)
        {
            path.Clear();
            LastExploredNodes = 0;
            LastWithoutSight = false;
            Prepare(geometry, flightHeight);
            double originI = Math.Floor((double)start.X / _cellSize);
            double originJ = Math.Floor((double)start.Z / _cellSize);
            if (!(Math.Abs(originI) < 1e9) || !(Math.Abs(originJ) < 1e9) || float.IsNaN(target.X) || float.IsNaN(target.Z))
            {
                return false;
            }

            _originI = (int)originI;
            _originJ = (int)originJ;

            // Cible en unités de case, relative au centre de la case de départ.
            float targetX = (target.X / _cellSize) - _originI - 0.5f;
            float targetZ = (target.Z / _cellSize) - _originJ - 0.5f;
            float reach = MathF.Max(range / _cellSize, 0.7072f);
            int startCell = Cell(0, 0);
            _cost[startCell] = 0;
            _parent[startCell] = -1;
            _seen[startCell] = _generation;
            _heapCount = 0;
            Push(startCell, Heuristic(0, 0, targetX, targetZ, reach));
            int fallback = -1;
            while (_heapCount > 0 && LastExploredNodes < _maxExploredNodes)
            {
                int cell = Pop();
                if (_closed[cell] == _generation)
                {
                    continue;
                }

                int x = (cell % _side) - _half;
                int z = (cell / _side) - _half;
                float dx = x - targetX;
                float dz = z - targetZ;
                bool inZone = range > 0f
                    ? (dx * dx) + (dz * dz) <= reach * reach
                    : MathF.Abs(dx) <= 0.5f && MathF.Abs(dz) <= 0.5f;
                if (inZone)
                {
                    if (sightHeight < 0f || geometry.IsLineClear(Center(x, z, sightHeight), sightTarget))
                    {
                        WritePath(cell, path);
                        return true;
                    }

                    if (fallback < 0)
                    {
                        fallback = cell;
                    }
                }

                LastExploredNodes++;
                _closed[cell] = _generation;
                for (int n = 0; n < 8; n++)
                {
                    int nx = x + StepX[n];
                    int nz = z + StepZ[n];
                    if (!IsPassable(nx, nz) || (n >= 4 && (!IsPassable(nx, z) || !IsPassable(x, nz))))
                    {
                        continue;
                    }

                    int next = Cell(nx, nz);
                    int cost = _cost[cell] + (n >= 4 ? Diagonal : Straight);
                    if (_closed[next] != _generation && (_seen[next] != _generation || cost < _cost[next]))
                    {
                        _cost[next] = cost;
                        _parent[next] = cell;
                        _seen[next] = _generation;
                        Push(next, cost + Heuristic(nx, nz, targetX, targetZ, reach));
                    }
                }
            }

            if (fallback < 0)
            {
                return false;
            }

            LastWithoutSight = true;
            WritePath(fallback, path);
            return true;
        }

        /// <summary>Minorant du coût restant : la distance à vol d'oiseau jusqu'au bord de la zone.</summary>
        private static int Heuristic(int x, int z, float targetX, float targetZ, float reach)
        {
            float dx = x - targetX;
            float dz = z - targetZ;
            return (int)(MathF.Max(0f, MathF.Sqrt((dx * dx) + (dz * dz)) - reach) * Straight);
        }

        /// <summary>Alloue d'avance tous les tampons pour cette géométrie, tas compris, comme
        /// <c>GridPathfinder.Reserve</c> : les recherches n'allouent ensuite plus rien.</summary>
        public void Reserve(IWorldGeometry geometry)
        {
            Prepare(geometry, null);
            int heap = (int)Math.Min(int.MaxValue, (8L * _maxExploredNodes) + 1);
            if (_heapKeys.Length < heap)
            {
                Array.Resize(ref _heapKeys, heap);
                Array.Resize(ref _heapCells, heap);
            }
        }

        private void Prepare(IWorldGeometry geometry, float? flightHeight)
        {
            _geometry = geometry;
            _flying = flightHeight.HasValue;
            _flightHeight = flightHeight ?? 0f;
            float cellSize = geometry.NavCellSize;
            if (cellSize != _cellSize)
            {
                _cellSize = cellSize;
                _half = (int)MathF.Ceiling(_maxRadius / cellSize);
                _side = (2 * _half) + 1;
                _cost = new int[_side * _side];
                _parent = new int[_cost.Length];
                _seen = new int[_cost.Length];
                _closed = new int[_cost.Length];
                _passable = new int[_cost.Length];
                _generation = 0;
            }

            _generation++;
        }

        private int Cell(int x, int z)
        {
            return ((z + _half) * _side) + x + _half;
        }

        private Vector3 Center(int x, int z, float y)
        {
            return new Vector3((_originI + x + 0.5f) * _cellSize, y, (_originJ + z + 0.5f) * _cellSize);
        }

        private bool IsPassable(int x, int z)
        {
            if (Math.Abs(x) > _half || Math.Abs(z) > _half)
            {
                return false;
            }

            int cell = Cell(x, z);
            if (_passable[cell] != _generation && _passable[cell] != -_generation)
            {
                _passable[cell] = Probe(x, z) ? _generation : -_generation;
            }

            return _passable[cell] > 0;
        }

        private bool Probe(int x, int z)
        {
            Vector3 center = Center(x, z, _flightHeight);
            if (!_flying)
            {
                return _geometry.IsWalkable(center);
            }

            float h = _cellSize * 0.5f;
            return !_geometry.IsOccupied(center)
                && !_geometry.IsOccupied(center + new Vector3(h, 0f, h))
                && !_geometry.IsOccupied(center + new Vector3(h, 0f, -h))
                && !_geometry.IsOccupied(center + new Vector3(-h, 0f, h))
                && !_geometry.IsOccupied(center + new Vector3(-h, 0f, -h));
        }

        private void WritePath(int goalCell, IList<Vector3> path)
        {
            int count = 0;
            for (int cell = goalCell; cell >= 0; cell = _parent[cell])
            {
                count++;
                path.Add(default);
            }

            for (int cell = goalCell; cell >= 0; cell = _parent[cell])
            {
                path[--count] = Center((cell % _side) - _half, (cell / _side) - _half, 0f);
            }
        }

        private void Push(int cell, int total)
        {
            if (_heapCount == _heapKeys.Length)
            {
                Array.Resize(ref _heapKeys, _heapCount * 2);
                Array.Resize(ref _heapCells, _heapCount * 2);
            }

            long key = ((long)total << 32) | (uint)cell;
            int index = _heapCount++;
            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (_heapKeys[parent] <= key)
                {
                    break;
                }

                _heapKeys[index] = _heapKeys[parent];
                _heapCells[index] = _heapCells[parent];
                index = parent;
            }

            _heapKeys[index] = key;
            _heapCells[index] = cell;
        }

        private int Pop()
        {
            int top = _heapCells[0];
            _heapCount--;
            long key = _heapKeys[_heapCount];
            int cell = _heapCells[_heapCount];
            int index = 0;
            while (true)
            {
                int child = (2 * index) + 1;
                if (child >= _heapCount)
                {
                    break;
                }

                if (child + 1 < _heapCount && _heapKeys[child + 1] < _heapKeys[child])
                {
                    child++;
                }

                if (key <= _heapKeys[child])
                {
                    break;
                }

                _heapKeys[index] = _heapKeys[child];
                _heapCells[index] = _heapCells[child];
                index = child;
            }

            _heapKeys[index] = key;
            _heapCells[index] = cell;
            return top;
        }
    }
}
