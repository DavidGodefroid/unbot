using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Navigation;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Spawning;

namespace Game.Core.Testing
{
    /// <summary>Réglages du joueur simulé : son adresse et sa prudence, pas l'équilibrage du jeu.</summary>
    public sealed class SimulatedPlayerOptions
    {
        /// <summary>Erreur de visée maximale, en degrés, tirée à chaque pas autour du point visé.</summary>
        public float AimErrorDegrees { get; set; } = 1f;

        public float WalkSpeedMetersPerSecond { get; set; } = 1.4f;

        public float StandingEyeHeightMeters { get; set; } = 1.6f;

        public float CrouchedEyeHeightMeters { get; set; } = 0.9f;

        /// <summary>Vitesse verticale du téléphone quand le joueur s'accroupit ou se relève.</summary>
        public float StanceSpeedMetersPerSecond { get; set; } = 1.5f;

        /// <summary>Demi-côté du carré où il cherche un point à couvert.</summary>
        public float CoverSearchRadiusMeters { get; set; } = 5f;

        /// <summary>Avancement de la visée d'un robot (0 à 1) à partir duquel il se met à couvert ;
        /// au-delà de 1, il ne se met jamais à couvert.</summary>
        public float TakeCoverAtAimProgress { get; set; } = 0.4f;

        /// <summary>Demi-côté du carré où il cherche à s'éloigner quand la simulation dit que les
        /// robots n'ont pas la place d'apparaître.</summary>
        public float MakeRoomRadiusMeters { get; set; } = 10f;

        /// <summary>Vise le point faible plutôt que le centre du corps.</summary>
        public bool AimAtWeakPoint { get; set; } = true;

        /// <summary>Va chercher les objets qui lui servent.</summary>
        public bool CollectsPickups { get; set; } = true;
    }

    /// <summary>
    /// Joueur simulé pour les tests de bout en bout : une politique déterministe, semée, qui pilote
    /// un <see cref="FakePlayerPose"/> et rend l'entrée du pas suivant. Appeler <see cref="Next"/>
    /// avant chaque <see cref="GameSimulation.Step"/>.
    /// </summary>
    /// <remarks>
    /// À chaque pas : il vise le robot visible le plus menaçant (celui qui le vise, puis le plus proche)
    /// avec une erreur de visée, tire, recharge quand il ne voit personne, prend la meilleure arme qui a
    /// des munitions. Quand un robot le vise avec une ligne dégagée, il rejoint le point le plus vite
    /// atteint (debout ou accroupi) d'où la ligne de chaque robot qui le vise est coupée, et y reste tant
    /// que ces robots visent ou tirent. Sinon il va chercher un objet utile, ou revient vers l'endroit
    /// d'où il tirait ; s'il n'y voit toujours aucun robot, il rejoint le point le plus proche d'où il
    /// peut en toucher un, qui devient son poste de tir. Il marche sur la grille de navigation par A*, sans jamais
    /// dépasser sa vitesse de marche. Quand les robots n'ont pas la place d'apparaître, il marche vers le
    /// point praticable le plus éloigné. En pause il demande la reprise ; hors combat il ne fait rien.
    /// </remarks>
    public sealed partial class SimulatedPlayer
    {
        private const float Dt = (float)GameSimulation.StepSeconds;
        private const float Reached = 1e-3f;

        private readonly GameSimulation _simulation;
        private readonly FakePlayerPose _pose;
        private readonly IWorldGeometry _geometry;
        private readonly BalanceConfig _config;
        private readonly SeededRandom _random;
        private readonly SimulatedPlayerOptions _options;
        private readonly GridPathfinder _pathfinder = new GridPathfinder(20000, 60f);
        private readonly List<Vector3> _path = new List<Vector3>();
        private int _pathIndex;
        private bool _hasGoal;
        private Vector3 _goal;
        private float _goalHeight;
        private bool _triggerWasHeld;

        public SimulatedPlayer(
            GameSimulation simulation,
            FakePlayerPose pose,
            IWorldGeometry geometry,
            BalanceConfig config,
            ulong seed,
            SimulatedPlayerOptions? options = null)
        {
            _simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));
            _pose = pose ?? throw new ArgumentNullException(nameof(pose));
            _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _random = new SeededRandom(seed);
            _options = options ?? new SimulatedPlayerOptions();
            _goalHeight = pose.Position.Y;
        }

        /// <summary>Déplace la pose d'un pas et rend l'entrée à passer à la simulation.</summary>
        public PlayerInput Next()
        {
            GameState state = _simulation.State;
            if (state != GameState.Combat)
            {
                _pose.Velocity = Vector3.Zero;
                _triggerWasHeld = false;
                _hasGoal = false;
                OnIdle();
                return new PlayerInput(resume: state == GameState.Paused);
            }

            Robot? target = Observe(out bool threatened);
            Decide(threatened, target != null);
            Move();
            return Shoot(target);
        }

        /// <summary>Point visé sur un robot : son point faible, ou le centre de son corps.</summary>
        private Vector3 AimPoint(Robot robot)
        {
            return _options.AimAtWeakPoint
                ? RobotBody.WeakPointOf(robot.Config, robot.Position)
                : RobotBody.CenterOf(robot.Config, robot.Position);
        }

        /// <summary>
        /// Vrai si un tir parti de <paramref name="eye"/> vers le point visé du robot l'atteindrait : le
        /// même rayon que le tir, sans la marge de bout de <c>IsLineClear</c>. Collé au coin d'un meuble,
        /// la ligne est « dégagée » alors que chaque balle part dans le meuble.
        /// </summary>
        private bool CanHit(Vector3 eye, Robot robot)
        {
            Vector3 toAim = AimPoint(robot) - eye;
            float distance = toAim.Length();
            float reach = distance - robot.Config.BodyRadiusMeters;
            return reach <= 0f || !_geometry.Raycast(eye, toAim / distance, reach, out _);
        }

        /// <summary>Cherche la cible et dit si un robot vise le joueur avec une ligne dégagée.</summary>
        private Robot? Observe(out bool threatened)
        {
            Vector3 eye = _pose.Position;
            IReadOnlyList<Robot> robots = _simulation.Robots;
            Robot? target = null;
            float best = float.NegativeInfinity;
            threatened = false;
            for (int i = 0; i < robots.Count; i++)
            {
                Robot robot = robots[i];
                if (robot.State == RobotState.Destroyed || robot.State == RobotState.Arriving)
                {
                    continue;
                }

                bool aiming = robot.State == RobotState.Aiming || robot.State == RobotState.Firing;
                if (aiming && robot.AimProgress >= _options.TakeCoverAtAimProgress - Reached
                    && _geometry.IsLineClear(robot.Muzzle, eye))
                {
                    threatened = true;
                    Remember(robot.Id);
                }

                float score = (aiming ? 100f : 0f) - Vector3.Distance(robot.Position, eye);
                if (score > best && CanHit(eye, robot))
                {
                    best = score;
                    target = robot;
                }
            }

            return target;
        }

        /// <summary>Avance vers le but courant, sur le chemin A*, et règle la hauteur du téléphone.</summary>
        private void Move()
        {
            Vector3 position = _pose.Position;
            Vector3 start = position;
            float reach = _options.WalkSpeedMetersPerSecond * Dt;
            while (_hasGoal && reach > 0f && _pathIndex < _path.Count)
            {
                Vector3 delta = new Vector3(_path[_pathIndex].X - position.X, 0f, _path[_pathIndex].Z - position.Z);
                float length = delta.Length();
                if (length <= reach)
                {
                    position += delta;
                    reach -= length;
                    _pathIndex++;
                }
                else
                {
                    position += delta * (reach / length);
                    reach = 0f;
                }
            }

            float climb = _goalHeight - position.Y;
            position.Y += Math.Clamp(climb, -_options.StanceSpeedMetersPerSecond * Dt, _options.StanceSpeedMetersPerSecond * Dt);
            _pose.Position = position;
            _pose.Velocity = (position - start) / Dt;
        }

        /// <summary>Vrai une fois au bout du chemin et à la bonne hauteur.</summary>
        private bool Arrived()
        {
            return !_hasGoal || (_pathIndex >= _path.Count && MathF.Abs(_goalHeight - _pose.Position.Y) <= Reached);
        }

        /// <summary>Prend un nouveau but. Rend faux, sans changer de but, s'il n'y a pas de chemin.</summary>
        private bool GoTo(Vector3 point, float height)
        {
            if (_hasGoal && Vector3.DistanceSquared(_goal, point) <= Reached && MathF.Abs(_goalHeight - height) <= Reached)
            {
                return true;
            }

            if (!_pathfinder.FindPath(_geometry, _pose.Position, point, _path))
            {
                _hasGoal = false;
                return false;
            }

            _hasGoal = true;
            _goal = point;
            _goalHeight = height;
            _pathIndex = 1;
            return true;
        }

        private void Stay()
        {
            _hasGoal = false;
        }

        /// <summary>Vise, choisit l'arme et presse la détente.</summary>
        private PlayerInput Shoot(Robot? target)
        {
            WeaponId wanted = WeaponId.Pistol;
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                bool loaded = _simulation.MagazineOf(weapon.Id) > 0 || (_simulation.ReserveOf(weapon.Id) ?? 0) > 0;
                if (weapon.ReserveMax.HasValue && _simulation.HasWeapon(weapon.Id) && loaded)
                {
                    wanted = weapon.Id;
                    break;
                }
            }

            WeaponConfig equipped = _config.Weapons[_simulation.Weapon];
            WeaponId? switchTo = wanted == equipped.Id ? (WeaponId?)null : wanted;
            if (target == null)
            {
                _triggerWasHeld = false;
                bool reload = _simulation.Magazine * 2 < equipped.Magazine && !_simulation.IsReloading;
                return new PlayerInput(reload: reload, switchTo: switchTo);
            }

            Vector3 eye = _pose.Position;
            Vector3 aim = AimPoint(target);
            float error = Vector3.Distance(aim, eye) * MathF.Tan(_options.AimErrorDegrees * MathF.PI / 180f);
            float side = ((_random.NextFloat() * 2f) - 1f) * error;
            float up = ((_random.NextFloat() * 2f) - 1f) * error;
            Vector3 toTarget = Vector3.Normalize(aim - eye);
            Vector3 right = new Vector3(toTarget.Z, 0f, -toTarget.X);
            _pose.LookAt(aim + (right * side) + new Vector3(0f, up, 0f));

            // Arme semi-automatique : un appui un pas sur deux. Automatique : détente tenue.
            bool held = equipped.FireMode == FireMode.Auto || !_triggerWasHeld;
            bool pressed = held && !_triggerWasHeld;
            _triggerWasHeld = held;
            return new PlayerInput(held, pressed, switchTo: switchTo, zoom: equipped.ZoomFactor > 1f);
        }

        private bool NeedsAmmo()
        {
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (weapon.ReserveMax is int max && _simulation.HasWeapon(weapon.Id) && _simulation.ReserveOf(weapon.Id) < max)
                {
                    return true;
                }
            }

            return false;
        }

        partial void OnIdle();

        partial void Remember(uint robotId);

        partial void Decide(bool threatened, bool seesTarget);

        /// <summary>Objet le plus proche qui sert au joueur, s'il y en a un.</summary>
        private bool FindUsefulPickup(out Vector3 position)
        {
            position = default;
            float best = float.PositiveInfinity;
            IReadOnlyList<PickupEvent> pickups = _simulation.Pickups;
            for (int i = 0; _options.CollectsPickups && i < pickups.Count; i++)
            {
                PickupEvent pickup = pickups[i];
                bool useful = pickup.Type == PickupType.Medkit ? _simulation.Health < _simulation.MaxHealth
                    : pickup.Type != PickupType.AmmoCrate || NeedsAmmo();
                float distance = Vector3.Distance(pickup.Position, _pose.Position);
                if (useful && distance < best)
                {
                    best = distance;
                    position = pickup.Position;
                }
            }

            return !float.IsPositiveInfinity(best);
        }
    }
}
