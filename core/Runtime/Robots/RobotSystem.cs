using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <summary>
    /// Machine à états des robots (annexe B). <see cref="Tick"/> fait avancer tous les robots
    /// d'un pas, dans l'ordre croissant de leur identifiant ; la simulation est en pause quand
    /// <see cref="Tick"/> n'est pas appelé. Le système ne touche ni à la vie ni à l'arsenal des
    /// joueurs : il écrit des <see cref="RobotEvent"/> dans la liste fournie, et les dégâts
    /// reçus entrent par <see cref="ApplyDamage"/>. Les robots ne se gênent pas entre eux.
    /// </summary>
    public sealed partial class RobotSystem
    {
        /// <summary>Tolérance sur les durées cumulées en simple précision.</summary>
        private const float TimeEpsilon = 1e-4f;

        private readonly RobotsConfig _config;
        private readonly RobotSystemOptions _options;
        private readonly IList<RobotEvent> _events;
        private readonly List<Robot> _robots = new List<Robot>();
        private readonly List<List<Vector3>> _freePaths = new List<List<Vector3>>();
        private IWorldGeometry _geometry = null!;
        private IReadOnlyList<RobotPlayerView> _players = Array.Empty<RobotPlayerView>();
        private IRandom _random = null!;
        private int _threatLevel;

        /// <param name="events">Liste où le système ajoute ses événements, dans l'ordre. L'appelant la vide.</param>
        public RobotSystem(RobotsConfig config, IList<RobotEvent> events, RobotSystemOptions? options = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _events = events ?? throw new ArgumentNullException(nameof(events));
            _options = options ?? new RobotSystemOptions();
            OnCreated();
        }

        /// <summary>Robots présents, par identifiant croissant. Un robot détruit y reste le
        /// temps de son explosion.</summary>
        public IReadOnlyList<Robot> Robots => _robots;

        /// <summary>Ajoute un robot en Arrivée. <paramref name="position"/> suit la convention de
        /// <see cref="RobotBody"/> ; le centre d'un robot volant est ramené dans sa tranche de vol.</summary>
        public Robot Spawn(uint id, RobotType type, Vector3 position)
        {
            int index = 0;
            while (index < _robots.Count && _robots[index].Id < id)
            {
                index++;
            }

            if (index < _robots.Count && _robots[index].Id == id)
            {
                throw new ArgumentException("Identifiant de robot déjà utilisé.", nameof(id));
            }

            RobotConfig config = _config[type];
            if (config.FlightHeightMeters is FloatRange flight)
            {
                position.Y = Math.Clamp(position.Y, flight.Min, flight.Max);
            }

            // La liste de chemin d'un robot retiré ressert : elle a déjà sa capacité.
            List<Vector3>? path = null;
            if (_freePaths.Count > 0)
            {
                path = _freePaths[_freePaths.Count - 1];
                _freePaths.RemoveAt(_freePaths.Count - 1);
            }

            // Chaque chemin reçoit la plus grande capacité déjà atteinte : un robot qui suit un chemin
            // aussi long qu'un autre avant lui ne fait pas grandir sa liste en plein combat.
            int capacity = 0;
            for (int n = 0; n < _robots.Count; n++)
            {
                capacity = Math.Max(capacity, _robots[n].Path.Capacity);
            }

            for (int n = 0; n < _freePaths.Count; n++)
            {
                capacity = Math.Max(capacity, _freePaths[n].Capacity);
            }

            path ??= new List<Vector3>(capacity);
            path.Capacity = Math.Max(path.Capacity, capacity);
            var robot = new Robot(id, config, position, path);
            _robots.Insert(index, robot);
            return robot;
        }

        /// <summary>
        /// Retire tous les robots, sans événement : mort du joueur, fin de partie. Le système reste
        /// utilisable et garde ses tampons (recherche de chemin, listes de travail, listes de chemin
        /// des robots) ; rien n'est réalloué au groupe suivant. Le numéro de séquence des tirs continue.
        /// </summary>
        public void Clear()
        {
            for (int n = 0; n < _robots.Count; n++)
            {
                _freePaths.Add(_robots[n].Path);
            }

            _robots.Clear();
        }

        /// <summary>
        /// Alloue d'avance les tampons de recherche de chemin pour cette géométrie. À appeler hors
        /// combat (fin du scan) : sinon ils sont alloués à la première recherche, en plein combat.
        /// </summary>
        public void Prepare(IWorldGeometry geometry)
        {
            _pathfinder.Reserve(geometry);
            _rangePathfinder.Reserve(geometry);
        }

        public Robot? Find(uint id)
        {
            for (int n = 0; n < _robots.Count; n++)
            {
                if (_robots[n].Id == id)
                {
                    return _robots[n];
                }
            }

            return null;
        }

        /// <summary>Retire de la vie à un robot. Sans effet (faux) sur un robot inconnu, détruit
        /// ou encore invulnérable au début de son Arrivée.</summary>
        public bool ApplyDamage(uint robotId, int amount, string byPlayerId)
        {
            Robot? robot = Find(robotId);
            if (robot == null || amount <= 0 || robot.State == RobotState.Destroyed
                || (robot.State == RobotState.Arriving && !Elapsed(robot.StateSeconds, _config.ArrivalInvulnerableSeconds)))
            {
                return false;
            }

            robot.Health = Math.Max(0, robot.Health - amount);
            if (robot.Health == 0)
            {
                robot.HasAttackToken = false;
                Enter(robot, RobotState.Destroyed);
                _events.Add(RobotEvent.Destroyed(robot.Id, robot.Config.Points, byPlayerId));
            }
            else
            {
                OnDamaged(robot, amount);
            }

            return true;
        }

        /// <summary>Avance la simulation de <paramref name="dt"/> secondes.</summary>
        /// <param name="dt">Durée du pas, en secondes.</param>
        /// <param name="geometry">Géométrie de l'hôte.</param>
        /// <param name="players">Joueurs visibles par la simulation ; l'ordre départage deux joueurs à égale distance.</param>
        /// <param name="threatLevel">Niveau de menace de la cellule, de 1 à 5.</param>
        /// <param name="random">Hasard de la simulation.</param>
        public void Tick(float dt, IWorldGeometry geometry, IReadOnlyList<RobotPlayerView> players, int threatLevel, IRandom random)
        {
            if (!(dt > 0f))
            {
                return;
            }

            _geometry = geometry;
            _players = players;
            _random = random;
            _threatLevel = threatLevel;
            BeginTick();
            for (int n = 0; n < _robots.Count; n++)
            {
                Robot robot = _robots[n];
                robot.StateSeconds += dt;
                if (robot.State == RobotState.Arriving)
                {
                    if (Elapsed(robot.StateSeconds, _config.ArrivalDurationSeconds))
                    {
                        Enter(robot, RobotState.Advancing);
                        _events.Add(RobotEvent.Arrived(robot.Id));
                    }
                }
                else if (robot.State != RobotState.Destroyed)
                {
                    UpdateActive(robot, dt);
                }
            }

            GrantTokens(dt);
            for (int n = _robots.Count - 1; n >= 0; n--)
            {
                if (_robots[n].State == RobotState.Destroyed && Elapsed(_robots[n].StateSeconds, _config.DestroyedDurationSeconds))
                {
                    _freePaths.Add(_robots[n].Path);
                    _robots.RemoveAt(n);
                }
            }
        }

        private static bool Elapsed(float timer, float duration)
        {
            return timer >= duration - TimeEpsilon;
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }

        private static void Enter(Robot robot, RobotState state)
        {
            robot.State = state;
            robot.StateSeconds = 0f;
            robot.WantsToken = false;
            robot.AimProgress = 0f;
            robot.HasPath = false;
            robot.PathBlocked = false;
            robot.DecisionTimer = 0f;
            robot.NoCoverNearby = false;
            robot.CoverPhase = 0;
            robot.DestinationChosen = false;
            robot.PathWithoutSight = false;
            robot.Backoff = 0f;
            robot.Flanking = false;
            robot.FlankStage = 0;
            robot.FlankLength = float.PositiveInfinity;
        }

        partial void OnCreated();

        partial void BeginTick();

        partial void OnDamaged(Robot robot, int amount);

        partial void UpdateActive(Robot robot, float dt);

        partial void GrantTokens(float dt);
    }
}
