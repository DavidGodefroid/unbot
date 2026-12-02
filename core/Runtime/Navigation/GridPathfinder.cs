using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Navigation
{
    /// <summary>
    /// A* sur la grille de navigation de <see cref="IWorldGeometry"/> : huit voisins, sans
    /// couper les coins, heuristique octile. Coûts entiers et ordre de départage fixe, donc
    /// le même monde donne le même chemin sur toutes les plateformes. N'interroge que
    /// <see cref="IWorldGeometry.IsWalkable"/> et <see cref="IWorldGeometry.NavCellSize"/>.
    /// Les tampons sont gardés d'un appel à l'autre : pas d'allocation en régime établi.
    /// Une instance ne sert qu'à un fil à la fois.
    /// </summary>
    public sealed class GridPathfinder
    {
        private const int Straight = 1000;
        private const int Diagonal = 1414;
        private const double MaxCellIndex = 1e9;

        // Ordre fixe des voisins : les quatre côtés, puis les quatre coins.
        private static readonly int[] StepX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] StepZ = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private readonly int _maxExploredNodes;
        private readonly float _maxRadius;
        private IWorldGeometry? _geometry;
        private float _cellSize;
        private int _half;
        private int _side;
        private int _radiusSquared;
        private int _originI;
        private int _originJ;
        private int _generation;
        private int[] _cost = Array.Empty<int>();
        private int[] _parent = Array.Empty<int>();
        private int[] _seen = Array.Empty<int>();
        private int[] _closed = Array.Empty<int>();
        private int[] _walkable = Array.Empty<int>();
        private long[] _heapKeys = new long[256];
        private int[] _heapCells = new int[256];
        private int _heapCount;

        /// <param name="maxExploredNodes">Nombre maximal de cases développées par recherche.</param>
        /// <param name="maxRadius">Distance maximale au départ de toute case du chemin, en mètres.</param>
        public GridPathfinder(int maxExploredNodes, float maxRadius)
        {
            if (maxExploredNodes <= 0 || !(maxRadius > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(maxExploredNodes), "Les bornes doivent être positives.");
            }

            _maxExploredNodes = maxExploredNodes;
            _maxRadius = maxRadius;
        }

        /// <summary>Nombre de cases développées par la dernière recherche.</summary>
        public int LastExploredNodes { get; private set; }

        /// <summary>
        /// Cherche le plus court chemin de <paramref name="start"/> à <paramref name="goal"/>.
        /// Vide <paramref name="path"/> puis, en cas de succès, y écrit les centres des cases
        /// à y = 0, de la case de départ à la case d'arrivée comprises. La case de départ
        /// n'a pas besoin d'être libre ; celle d'arrivée, si.
        /// </summary>
        /// <returns>Faux sans chemin, hors rayon, position non finie ou borne d'exploration atteinte :
        /// le robot reste sur place. Ne lève jamais d'exception pour une position quelconque.</returns>
        public bool FindPath(IWorldGeometry geometry, Vector3 start, Vector3 goal, IList<Vector3> path)
        {
            path.Clear();
            LastExploredNodes = 0;
            Prepare(geometry);

            // En double : une position lointaine ou non finie ne doit ni déborder ni lever d'exception.
            double originI = Math.Floor((double)start.X / _cellSize);
            double originJ = Math.Floor((double)start.Z / _cellSize);
            double deltaX = Math.Floor((double)goal.X / _cellSize) - originI;
            double deltaZ = Math.Floor((double)goal.Z / _cellSize) - originJ;
            if (!(Math.Abs(originI) < MaxCellIndex) || !(Math.Abs(originJ) < MaxCellIndex)
                || !(Math.Abs(deltaX) <= _half) || !(Math.Abs(deltaZ) <= _half))
            {
                return false;
            }

            _originI = (int)originI;
            _originJ = (int)originJ;
            int goalX = (int)deltaX;
            int goalZ = (int)deltaZ;
            if (!IsWalkable(goalX, goalZ))
            {
                return false;
            }

            int startCell = Cell(0, 0);
            int goalCell = Cell(goalX, goalZ);
            _cost[startCell] = 0;
            _parent[startCell] = -1;
            _seen[startCell] = _generation;
            _heapCount = 0;
            Push(startCell, Heuristic(0, 0, goalX, goalZ));

            while (_heapCount > 0)
            {
                int cell = Pop();
                if (_closed[cell] == _generation)
                {
                    continue;
                }

                if (cell == goalCell)
                {
                    WritePath(cell, path);
                    return true;
                }

                if (LastExploredNodes >= _maxExploredNodes)
                {
                    return false;
                }

                LastExploredNodes++;
                _closed[cell] = _generation;
                int x = (cell % _side) - _half;
                int z = (cell / _side) - _half;
                for (int n = 0; n < 8; n++)
                {
                    int nx = x + StepX[n];
                    int nz = z + StepZ[n];
                    if (!IsWalkable(nx, nz) || (n >= 4 && (!IsWalkable(nx, z) || !IsWalkable(x, nz))))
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
                        Push(next, cost + Heuristic(nx, nz, goalX, goalZ));
                    }
                }
            }

            return false;
        }

        private static int Heuristic(int x, int z, int goalX, int goalZ)
        {
            int dx = Math.Abs(goalX - x);
            int dz = Math.Abs(goalZ - z);
            return (Straight * Math.Max(dx, dz)) + ((Diagonal - Straight) * Math.Min(dx, dz));
        }

        /// <summary>
        /// Alloue d'avance tous les tampons pour cette géométrie : les cinq tableaux de la fenêtre de
        /// recherche (selon <c>NavCellSize</c> et le rayon maximal) et le tas à sa taille maximale (huit
        /// voisins par case développée). Après cet appel, <see cref="FindPath"/> n'alloue plus rien
        /// tant que la taille des cases ne change pas. Sans lui, ces tampons sont alloués à la
        /// première recherche, soit plus d'un mégaoctet au milieu d'un combat.
        /// </summary>
        public void Reserve(IWorldGeometry geometry)
        {
            Prepare(geometry ?? throw new ArgumentNullException(nameof(geometry)));
            int heap = (int)Math.Min(int.MaxValue, (8L * _maxExploredNodes) + 1);
            if (_heapKeys.Length < heap)
            {
                Array.Resize(ref _heapKeys, heap);
                Array.Resize(ref _heapCells, heap);
            }
        }

        private void Prepare(IWorldGeometry geometry)
        {
            _geometry = geometry;
            float cellSize = geometry.NavCellSize;
            if (cellSize != _cellSize)
            {
                _cellSize = cellSize;
                float radiusInCells = _maxRadius / cellSize;
                _half = (int)MathF.Ceiling(radiusInCells);
                _side = (2 * _half) + 1;
                _radiusSquared = (int)MathF.Floor((radiusInCells * radiusInCells) + 1e-3f);
                _cost = new int[_side * _side];
                _parent = new int[_cost.Length];
                _seen = new int[_cost.Length];
                _closed = new int[_cost.Length];
                _walkable = new int[_cost.Length];
                _generation = 0;
            }

            _generation++;
        }

        private int Cell(int x, int z)
        {
            return ((z + _half) * _side) + x + _half;
        }

        /// <summary>Case libre et dans le rayon. Chaque case n'est demandée qu'une fois par recherche.</summary>
        private bool IsWalkable(int x, int z)
        {
            if (Math.Abs(x) > _half || Math.Abs(z) > _half || (x * x) + (z * z) > _radiusSquared)
            {
                return false;
            }

            int cell = Cell(x, z);
            if (_walkable[cell] != _generation && _walkable[cell] != -_generation)
            {
                var center = new Vector3((_originI + x + 0.5f) * _cellSize, 0f, (_originJ + z + 0.5f) * _cellSize);
                _walkable[cell] = _geometry!.IsWalkable(center) ? _generation : -_generation;
            }

            return _walkable[cell] > 0;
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
                int i = _originI + (cell % _side) - _half;
                int j = _originJ + (cell / _side) - _half;
                path[--count] = new Vector3((i + 0.5f) * _cellSize, 0f, (j + 0.5f) * _cellSize);
            }
        }

        /// <summary>Tas binaire trié par coût total, puis par numéro de case : départage fixe.</summary>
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
