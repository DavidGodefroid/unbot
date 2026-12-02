using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Testing
{
    /// <content>Grille de navigation et surface jouable (annexe E).</content>
    public sealed partial class FakeWorldGeometry
    {
        private const byte OffFloor = 0;
        private const byte Free = 1;
        private const byte Blocked = 2;
        private const float Epsilon = 1e-4f;

        private int _minI;
        private int _minJ;
        private int _width;
        private int _depth;
        private byte[] _cells = Array.Empty<byte>();
        private bool[] _visited = Array.Empty<bool>();
        private int[] _queue = Array.Empty<int>();
        private IPlayerPose? _pose;
        private Vector3 _playerPosition;
        private Vector3 _areaOrigin;
        private float _playableArea;
        private bool _cellsDirty = true;
        private bool _areaDirty = true;

        /// <summary>
        /// Position du joueur dont part le calcul de <see cref="PlayableArea"/> et de la zone reliée :
        /// celle de la pose suivie (<see cref="Follow"/>), sinon la dernière valeur posée ici. La poser
        /// à la main cesse de suivre la pose.
        /// </summary>
        public Vector3 PlayerPosition
        {
            get => _pose?.Position ?? _playerPosition;
            set
            {
                _pose = null;
                _playerPosition = value;
                _areaDirty = true;
            }
        }

        /// <summary>Suit cette pose : <see cref="PlayerPosition"/>, la surface jouable et les points
        /// d'apparition partent désormais de sa position, relue à chaque requête, comme la grille
        /// d'occupation réelle suit le téléphone.</summary>
        public void Follow(IPlayerPose pose)
        {
            _pose = pose ?? throw new ArgumentNullException(nameof(pose));
            _areaDirty = true;
        }

        /// <inheritdoc />
        /// <remarks>Cases reliées par leurs côtés (un passage en diagonale entre deux coins ne
        /// relie rien). Nulle si le joueur n'est pas sur une case libre.</remarks>
        public float PlayableArea
        {
            get
            {
                EnsureCells();
                Vector3 origin = PlayerPosition;
                if (_areaDirty || origin.X != _areaOrigin.X || origin.Z != _areaOrigin.Z)
                {
                    _areaOrigin = origin;
                    _playableArea = FloodFill() * NavCellSize * NavCellSize;
                    _areaDirty = false;
                }

                return _playableArea;
            }
        }

        /// <inheritdoc />
        public bool IsWalkable(Vector3 position)
        {
            EnsureCells();
            int i = (int)MathF.Floor(position.X / NavCellSize) - _minI;
            int j = (int)MathF.Floor(position.Z / NavCellSize) - _minJ;
            return CellAt(i, j) == Free;
        }

        partial void InitNavigation()
        {
            // Seules les cases entièrement sur le sol comptent.
            _minI = (int)MathF.Ceiling((_minX / NavCellSize) - 1e-3f);
            _minJ = (int)MathF.Ceiling((_minZ / NavCellSize) - 1e-3f);
            _width = Math.Max(0, (int)MathF.Floor((_maxX / NavCellSize) + 1e-3f) - _minI);
            _depth = Math.Max(0, (int)MathF.Floor((_maxZ / NavCellSize) + 1e-3f) - _minJ);
            _cells = new byte[_width * _depth];
            _visited = new bool[_cells.Length];
            _queue = new int[_cells.Length];
        }

        partial void OnBoxesChanged()
        {
            _cellsDirty = true;
        }

        private byte CellAt(int i, int j)
        {
            return i >= 0 && i < _width && j >= 0 && j < _depth ? _cells[(j * _width) + i] : OffFloor;
        }

        private Vector3 CellCenter(int index)
        {
            return new Vector3(
                ((index % _width) + _minI + 0.5f) * NavCellSize,
                0f,
                ((index / _width) + _minJ + 0.5f) * NavCellSize);
        }

        private bool BlocksNavigation(in Box box)
        {
            return box.Min.Y < NavSliceMax && box.Max.Y > NavSliceMin;
        }

        private void EnsureCells()
        {
            if (!_cellsDirty)
            {
                return;
            }

            Array.Fill(_cells, Free);
            for (int n = 0; n < _boxes.Count; n++)
            {
                Box box = _boxes[n];
                if (!BlocksNavigation(box))
                {
                    continue;
                }

                // Une boîte qui effleure le bord d'une case ne la bloque pas.
                int i0 = Math.Max(0, (int)MathF.Floor((box.Min.X + Epsilon) / NavCellSize) - _minI);
                int i1 = Math.Min(_width - 1, (int)MathF.Floor((box.Max.X - Epsilon) / NavCellSize) - _minI);
                int j0 = Math.Max(0, (int)MathF.Floor((box.Min.Z + Epsilon) / NavCellSize) - _minJ);
                int j1 = Math.Min(_depth - 1, (int)MathF.Floor((box.Max.Z - Epsilon) / NavCellSize) - _minJ);
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        _cells[(j * _width) + i] = Blocked;
                    }
                }
            }

            _cellsDirty = false;
            _areaDirty = true;
        }

        private int FloodFill()
        {
            int startI = (int)MathF.Floor(_areaOrigin.X / NavCellSize) - _minI;
            int startJ = (int)MathF.Floor(_areaOrigin.Z / NavCellSize) - _minJ;
            Array.Clear(_visited, 0, _visited.Length);
            if (CellAt(startI, startJ) != Free)
            {
                return 0;
            }

            int head = 0;
            int tail = 0;
            _queue[tail++] = (startJ * _width) + startI;
            _visited[_queue[0]] = true;
            while (head < tail)
            {
                int index = _queue[head++];
                int i = index % _width;
                int j = index / _width;
                Visit(i - 1, j, ref tail);
                Visit(i + 1, j, ref tail);
                Visit(i, j - 1, ref tail);
                Visit(i, j + 1, ref tail);
            }

            return tail;
        }

        private void Visit(int i, int j, ref int tail)
        {
            if (CellAt(i, j) == Free && !_visited[(j * _width) + i])
            {
                _visited[(j * _width) + i] = true;
                _queue[tail++] = (j * _width) + i;
            }
        }
    }
}
