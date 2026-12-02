using System;

namespace Game.AR.World
{
    /// <summary>
    /// Zone du joueur (annexe E, « surface jouable ») : les cases libres reliées à la case du
    /// joueur par leurs côtés. Un passage en diagonale entre deux coins ne relie rien, comme
    /// dans <c>FakeWorldGeometry</c>. Un seul thread à la fois.
    /// </summary>
    public sealed class PlayableZone
    {
        bool[] _member = Array.Empty<bool>();
        int[] _queue = Array.Empty<int>();
        int _minI;
        int _minJ;
        int _width;
        int _depth;

        /// <summary>Nombre de cases de la zone.</summary>
        public int CellCount { get; private set; }

        /// <summary>Aire de la zone, en m².</summary>
        public float Area { get; private set; }

        /// <summary>Vrai si la case (i, j) fait partie de la zone.</summary>
        public bool Contains(int i, int j)
        {
            int x = i - _minI;
            int z = j - _minJ;
            return x >= 0 && x < _width && z >= 0 && z < _depth && _member[(z * _width) + x];
        }

        /// <summary>
        /// Recalcule la zone depuis la case qui contient (x, z). Si cette case n'est pas libre,
        /// part de la case libre la plus proche dont le centre est à moins de
        /// <paramref name="snapRadius"/> mètres ; s'il n'y en a pas, la zone est vide.
        /// </summary>
        public void Fill(NavigationGrid grid, float x, float z, float snapRadius)
        {
            _minI = grid.MinI;
            _minJ = grid.MinJ;
            _width = grid.Width;
            _depth = grid.Depth;
            int count = _width * _depth;
            if (_member.Length < count)
            {
                _member = new bool[count];
                _queue = new int[count];
            }

            Array.Clear(_member, 0, count);
            CellCount = 0;
            Area = 0f;
            if (count == 0 || !TryStart(grid, x, z, snapRadius, out int startI, out int startJ))
            {
                return;
            }

            int head = 0;
            int tail = 0;
            Visit(grid, startI, startJ, ref tail);
            while (head < tail)
            {
                int index = _queue[head++];
                int i = (index % _width) + _minI;
                int j = (index / _width) + _minJ;
                Visit(grid, i - 1, j, ref tail);
                Visit(grid, i + 1, j, ref tail);
                Visit(grid, i, j - 1, ref tail);
                Visit(grid, i, j + 1, ref tail);
            }

            CellCount = tail;
            Area = tail * grid.CellSize * grid.CellSize;
        }

        static bool TryStart(NavigationGrid grid, float x, float z, float snapRadius, out int startI, out int startJ)
        {
            startI = grid.Coord(x);
            startJ = grid.Coord(z);
            if (float.IsNaN(x + z) || float.IsInfinity(x + z))
            {
                return false;
            }

            if (grid.IsFree(startI, startJ))
            {
                return true;
            }

            float size = grid.CellSize;
            int reach = (int)MathF.Ceiling(snapRadius / size);
            float best = snapRadius * snapRadius;
            bool found = false;
            int centerI = startI;
            int centerJ = startJ;
            for (int j = centerJ - reach; j <= centerJ + reach; j++)
            {
                for (int i = centerI - reach; i <= centerI + reach; i++)
                {
                    float dx = ((i + 0.5f) * size) - x;
                    float dz = ((j + 0.5f) * size) - z;
                    float distance = (dx * dx) + (dz * dz);
                    if (distance < best && grid.IsFree(i, j))
                    {
                        best = distance;
                        startI = i;
                        startJ = j;
                        found = true;
                    }
                }
            }

            return found;
        }

        void Visit(NavigationGrid grid, int i, int j, ref int tail)
        {
            int x = i - _minI;
            int z = j - _minJ;
            if (x < 0 || x >= _width || z < 0 || z >= _depth)
            {
                return;
            }

            int index = (z * _width) + x;
            if (!_member[index] && grid.IsFree(i, j))
            {
                _member[index] = true;
                _queue[tail++] = index;
            }
        }
    }
}
