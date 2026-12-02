using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Game.AR.Occupancy;
using Game.Core.Contracts;

namespace Game.AR.World
{
    /// <summary>
    /// <see cref="IWorldGeometry"/> du jeu réel : assemble l'instantané de la grille d'occupation,
    /// le sol, la grille de navigation et la zone du joueur. Sans dépendance à Unity. Toutes les
    /// positions reçues et rendues sont dans le repère du jeu (y = 0 au sol détecté) ;
    /// <see cref="Frame"/> fait le passage depuis le repère de la session.
    /// <para>Le sol et la navigation sont recalculés en trois temps, comme la grille
    /// d'occupation : <see cref="PrepareBuild"/> sur le thread du jeu, <see cref="BuildBack"/>
    /// sur un thread quelconque (il ne touche qu'à la grille de travail), <see cref="Swap"/> sur
    /// le thread du jeu. Entre deux échanges, les requêtes voient un état stable.
    /// <see cref="Raycast"/>, <see cref="IsLineClear"/>, <see cref="IsOccupied"/> et
    /// <see cref="IsWalkable"/> n'allouent rien.</para>
    /// <para>Écarts connus avec <c>FakeWorldGeometry</c> : le sol mesuré est fait de voxels
    /// pleins, donc <see cref="IsOccupied"/> est vrai dans les 10 cm au-dessus du sol et une
    /// ligne qui rase le sol peut être coupée ; les points de couverture sont pris dans la zone
    /// du joueur ; la zone part de la case libre la plus proche si la caméra surplombe un obstacle.</para>
    /// </summary>
    public sealed class ArWorldGeometry : IWorldGeometry
    {
        /// <summary>Borne du nombre de voxels du sol qu'un rayon rasant peut traverser avant
        /// y = 0 ; au-delà, le dernier voxel rencontré arrête le rayon.</summary>
        const int MaxFloorVoxelsPerRay = 1024;

        /// <summary>Avance minimale entre deux voxels du sol traversés, en mètres.</summary>
        const float FloorVoxelStep = 1e-3f;

        const int Idle = 0;
        const int Prepared = 1;
        const int Built = 2;

        readonly OccupancySnapshot _occupancy;
        readonly WorldSettings _settings;
        readonly FloorEstimate _floor;
        readonly List<HorizontalPlane> _planes = new List<HorizontalPlane>();
        readonly PlayableZone _zone = new PlayableZone();
        readonly PointFinder _finder = new PointFinder();
        NavigationGrid _front;
        NavigationGrid _back;
        Vector3 _buildCamera;
        Vector3 _player;
        float _backFloor;
        bool _backHasFloor;
        bool _zoneDirty = true;
        int _zoneI;
        int _zoneJ;
        int _phase;

        /// <param name="occupancy">Instantané de la grille d'occupation, repère de la session.</param>
        /// <param name="settings">Réglages ; <c>null</c> pour ceux de l'annexe E.</param>
        public ArWorldGeometry(OccupancySnapshot occupancy, WorldSettings settings = null)
        {
            _occupancy = occupancy ?? throw new ArgumentNullException(nameof(occupancy));
            _settings = (settings ?? new WorldSettings()).ValidatedCopy();
            _floor = new FloorEstimate(_settings);
            _front = new NavigationGrid(_settings);
            _back = new NavigationGrid(_settings);
        }

        /// <summary>Passage entre le repère de la session et celui du jeu.</summary>
        public FloorFrame Frame { get; } = new FloorFrame();

        /// <summary>Grille de navigation lue par les requêtes.</summary>
        public NavigationGrid Navigation => _front;

        /// <summary>Version des plans passée au dernier <see cref="PrepareBuild"/>.</summary>
        public int PlanesVersion { get; private set; } = -1;

        /// <inheritdoc />
        public float NavCellSize => _front.CellSize;

        /// <inheritdoc />
        /// <remarks>Cases sur le sol détecté, libres ou non, dans la fenêtre de navigation.</remarks>
        public float DetectedFloorArea => _front.DetectedFloorArea;

        /// <inheritdoc />
        public float PlayableArea
        {
            get
            {
                EnsureZone();
                return _zone.Area;
            }
        }

        /// <summary>Position de la caméra du joueur, repère de la session. À appeler à chaque
        /// image : la zone du joueur n'est recalculée que si sa case en sort.</summary>
        public void SetPlayer(Vector3 sessionPosition)
        {
            _player = sessionPosition;
            int i = _front.Coord(sessionPosition.X);
            int j = _front.Coord(sessionPosition.Z);
            if ((i != _zoneI || j != _zoneJ) && !_zone.Contains(i, j))
            {
                _zoneDirty = true;
            }
        }

        /// <summary>Vrai si l'occupation ou les plans ont changé depuis la dernière construction.</summary>
        public bool IsStale(int planesVersion)
        {
            return planesVersion != PlanesVersion || _occupancy.Version != _front.SourceVersion;
        }

        /// <summary>Premier temps, thread du jeu : copie les plans et la position du joueur
        /// pour la construction.</summary>
        /// <param name="planes">Plans horizontaux, repère de la session ; peut être <c>null</c>.</param>
        /// <param name="planesVersion">Compteur de l'appelant, changé à chaque modification des plans.</param>
        /// <exception cref="InvalidOperationException">Une construction est déjà en cours :
        /// préparée et pas encore échangée (<see cref="Swap"/>) ni abandonnée
        /// (<see cref="CancelBuild"/>).</exception>
        public void PrepareBuild(IReadOnlyList<HorizontalPlane> planes, int planesVersion)
        {
            if (Interlocked.CompareExchange(ref _phase, Prepared, Idle) != Idle)
            {
                throw new InvalidOperationException("Une reconstruction du sol et de la navigation est déjà en cours.");
            }

            _planes.Clear();
            for (int n = 0; planes != null && n < planes.Count; n++)
            {
                _planes.Add(planes[n]);
            }

            PlanesVersion = planesVersion;
            _buildCamera = _player;
        }

        /// <summary>Deuxième temps, thread quelconque : estime le sol et construit la grille de
        /// travail. Aucune publication de la grille d'occupation, aucun <see cref="PrepareBuild"/>
        /// ni <see cref="Swap"/> pendant l'appel.</summary>
        /// <exception cref="InvalidOperationException">Pas de <see cref="PrepareBuild"/> en attente.</exception>
        public void BuildBack()
        {
            if (Volatile.Read(ref _phase) != Prepared)
            {
                throw new InvalidOperationException("BuildBack sans PrepareBuild.");
            }

            _backHasFloor = Frame.HasFloor;
            _backFloor = Frame.FloorHeight;
            if (_floor.TryEstimate(_planes, _occupancy, _buildCamera, out float estimate)
                && (!_backHasFloor || MathF.Abs(estimate - _backFloor) > _settings.FloorHysteresis))
            {
                _backFloor = estimate;
                _backHasFloor = true;
            }

            if (_backHasFloor)
            {
                _back.Build(_occupancy, _planes, _backFloor, _buildCamera);
            }
            else
            {
                // Sans sol, pas de repère du jeu : rien n'est praticable.
                _back.Clear(_occupancy.Version);
            }

            Volatile.Write(ref _phase, Built);
        }

        /// <summary>Abandonne la construction préparée, par exemple après l'échec de
        /// <see cref="BuildBack"/> : la grille des requêtes reste celle d'avant, et
        /// <see cref="IsStale"/> reste vrai. À appeler sur le thread du jeu, quand
        /// <see cref="BuildBack"/> ne tourne pas.</summary>
        public void CancelBuild()
        {
            PlanesVersion = -1;
            Volatile.Write(ref _phase, Idle);
        }

        /// <summary>Troisième temps, thread du jeu : la grille de travail devient celle des
        /// requêtes, et le repère du jeu prend la hauteur de sol qui a servi à la construire.</summary>
        /// <exception cref="InvalidOperationException"><see cref="BuildBack"/> n'a pas terminé.</exception>
        public void Swap()
        {
            if (Interlocked.CompareExchange(ref _phase, Idle, Built) != Built)
            {
                throw new InvalidOperationException("Swap sans construction terminée.");
            }

            NavigationGrid built = _back;
            _back = _front;
            _front = built;
            if (_backHasFloor)
            {
                Frame.SetFloor(_backFloor);
            }

            _zoneDirty = true;
        }

        /// <summary>Les trois temps d'un coup, sur le thread appelant.</summary>
        /// <exception cref="InvalidOperationException">Une construction en trois temps est en
        /// cours (préparée, pas encore échangée) : la grille de travail est à elle.</exception>
        public void Rebuild(IReadOnlyList<HorizontalPlane> planes, int planesVersion = 0)
        {
            PrepareBuild(planes, planesVersion);
            BuildBack();
            Swap();
        }

        /// <inheritdoc />
        public bool IsOccupied(Vector3 position)
        {
            return _occupancy.IsOccupied(Frame.ToSession(position));
        }

        /// <inheritdoc />
        public bool IsWalkable(Vector3 position)
        {
            return _front.IsWalkable(position.X, position.Z);
        }

        /// <inheritdoc />
        public bool IsLineClear(Vector3 a, Vector3 b)
        {
            return _occupancy.IsLineClear(Frame.ToSession(a), Frame.ToSession(b));
        }

        /// <inheritdoc />
        /// <remarks>Premier voxel plein, à un voxel près. Le sol détecté arrête les rayons qui
        /// descendent, à y = 0 exactement : les voxels du sol nu (<see cref="IsBareFloorVoxel"/>)
        /// sont traversés jusqu'au point où le rayon atteint le sol, si ce point est sur le sol
        /// détecté. Tout autre voxel plein rencontré avant arrête le rayon à son entrée : le
        /// point rendu n'est jamais derrière un obstacle traversé.</remarks>
        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            hit = default;
            float length = direction.Length();
            if (!(length > 1e-6f) || float.IsInfinity(length))
            {
                return false;
            }

            // Point où le rayon atteint y = 0, retenu s'il est à portée et sur le sol détecté.
            Vector3 unit = direction / length;
            float floorDistance = float.PositiveInfinity;
            Vector3 floorPoint = default;
            if (origin.Y > 0f && unit.Y < 0f)
            {
                float reach = -origin.Y / unit.Y;
                floorPoint = new Vector3(origin.X + (unit.X * reach), 0f, origin.Z + (unit.Z * reach));
                if (reach <= maxDistance && _front.IsOnFloor(_front.Coord(floorPoint.X), _front.Coord(floorPoint.Z)))
                {
                    floorDistance = reach;
                }
            }

            // Le sol ne remplace que des voxels du sol nu : le parcours continue derrière eux
            // jusqu'à y = 0 et s'arrête au premier voxel d'obstacle. Jamais de point rendu
            // derrière un obstacle traversé (le pied d'un muret arrête le tir).
            Vector3 start = Frame.ToSession(origin);
            float from = 0f;
            float reachLimit = MathF.Min(maxDistance, floorDistance);
            for (int n = 0; n < MaxFloorVoxelsPerRay; n++)
            {
                if (!_occupancy.RaycastVoxel(start, unit, from, reachLimit, out float distance, out VoxelIndex voxel))
                {
                    break;
                }

                if (float.IsPositiveInfinity(floorDistance) || n == MaxFloorVoxelsPerRay - 1 || !IsBareFloorVoxel(voxel))
                {
                    // Voxel voisin du précédent : l'entrée est la sortie de celui-ci, pas la
                    // distance de reprise.
                    distance = n > 0 && distance <= from ? from - FloorVoxelStep : distance;
                    hit = new GeometryHit(origin + (unit * distance), distance);
                    return true;
                }

                from = MathF.Max(distance, ExitDistance(start, unit, voxel)) + FloorVoxelStep;
            }

            if (float.IsPositiveInfinity(floorDistance))
            {
                return false;
            }

            hit = new GeometryHit(floorPoint, floorDistance);
            return true;
        }

        /// <summary>
        /// Vrai si ce voxel plein est du sol nu : son centre est dans la bande du sol, sa
        /// colonne n'est pas pleine juste au-dessus de cette bande (deux couches regardées) et
        /// sa case de navigation ne porte pas d'obstacle. Le pied d'un mur, d'un muret ou d'un
        /// meuble n'en est donc pas. Sous une table, la case est bloquée : le voxel du sol y
        /// arrête le rayon à son entrée, un voxel au plus au-dessus du sol.
        /// </summary>
        bool IsBareFloorVoxel(VoxelIndex voxel)
        {
            float size = _occupancy.VoxelSize;
            float top = Frame.FloorHeight + _settings.VoxelFloorBand;
            if (((voxel.Y + 0.5f) * size) > top)
            {
                return false;
            }

            // Première couche dont le centre est au-dessus de la bande du sol.
            int above = (int)MathF.Floor((top / size) - 0.5f) + 1;
            if (_occupancy.IsVoxelFull(voxel.X, above, voxel.Z) || _occupancy.IsVoxelFull(voxel.X, above + 1, voxel.Z))
            {
                return false;
            }

            return !_front.HasObstacle(_front.Coord((voxel.X + 0.5f) * size), _front.Coord((voxel.Z + 0.5f) * size));
        }

        /// <summary>Distance à laquelle le rayon sort du voxel.</summary>
        float ExitDistance(Vector3 origin, Vector3 unit, VoxelIndex voxel)
        {
            float size = _occupancy.VoxelSize;
            float exit = float.PositiveInfinity;
            Leave(origin.X, unit.X, voxel.X * size, size, ref exit);
            Leave(origin.Y, unit.Y, voxel.Y * size, size, ref exit);
            Leave(origin.Z, unit.Z, voxel.Z * size, size, ref exit);
            return exit;
        }

        static void Leave(float origin, float direction, float min, float size, ref float exit)
        {
            if (MathF.Abs(direction) > 1e-9f)
            {
                exit = MathF.Min(exit, ((direction > 0f ? min + size : min) - origin) / direction);
            }
        }

        /// <inheritdoc />
        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            EnsureZone();
            return _finder.FindSpawnPoints(_front, _zone, _occupancy, in query, _settings.SpawnSightHeight, results);
        }

        /// <inheritdoc />
        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results)
        {
            EnsureZone();
            return _finder.FindCoverPoints(_front, _zone, _occupancy, in query, results);
        }

        void EnsureZone()
        {
            if (_zoneDirty)
            {
                _zone.Fill(_front, _player.X, _player.Z, _settings.PlayerSnapRadius);
                _zoneI = _front.Coord(_player.X);
                _zoneJ = _front.Coord(_player.Z);
                _zoneDirty = false;
            }
        }
    }
}
