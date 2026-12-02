using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;

namespace Game.App
{
    /// <summary>Un robot à afficher, dans le repère LOCAL.</summary>
    public readonly struct SquadRobotView
    {
        public SquadRobotView(SquadRobotPose pose, RobotType type, float stateSeconds, int health)
        {
            Pose = pose;
            Type = type;
            StateSeconds = stateSeconds;
            Health = health;
        }

        public SquadRobotPose Pose { get; }

        public RobotType Type { get; }

        /// <summary>Temps passé dans l'état courant, vu de ce téléphone (animation).</summary>
        public float StateSeconds { get; }

        /// <summary>Vie d'après le serveur ; -1 si inconnue.</summary>
        public int Health { get; }
    }

    /// <summary>Un coéquipier à afficher (marqueur, relève), repère LOCAL.</summary>
    public readonly struct SquadTeammateView
    {
        public SquadTeammateView(uint seat, Vector3 camera, PlayerStatus status)
        {
            Seat = seat;
            Camera = camera;
            Status = status;
        }

        public uint Seat { get; }

        public Vector3 Camera { get; }

        public PlayerStatus Status { get; }
    }

    /// <summary>Un tir de robot qui visait le joueur local, et sa réponse (section 5).</summary>
    public readonly struct SquadIncomingShot
    {
        public SquadIncomingShot(uint robotId, Vector3 muzzle, bool blocked)
        {
            RobotId = robotId;
            Muzzle = muzzle;
            Blocked = blocked;
        }

        public uint RobotId { get; }

        /// <summary>Bouche du canon, repère local (flèche de la direction des dégâts).</summary>
        public Vector3 Muzzle { get; }

        public bool Blocked { get; }
    }

    /// <summary>
    /// Le jeu d'un téléphone en escouade (section 5, « qui décide quoi ») à la place de la simulation
    /// solo. À chaque pas : le transport envoie et reçoit, l'état du match suit le serveur ; l'hôte de
    /// géométrie fait tourner <c>SquadHostSimulation</c> sur sa géométrie mise dans le repère de
    /// l'escouade et envoie robots, placements et tirs (<c>SquadSession.Host.cs</c>) ; chaque joueur
    /// affiche les robots (ceux de l'hôte, ou interpolés à 150 ms) et ses coéquipiers dans son repère
    /// local, répond aux tirs qui le visent par sa ligne de vue locale, tire avec ses armes et envoie sa
    /// pose avec <c>in_cover</c> (règle de couverture de la section 4). Tout ce qui part est converti
    /// vers le repère de l'escouade, tout ce qui arrive vers le repère local. Reprend le banc de #23
    /// (<c>SquadPhone</c>, <c>SquadBot</c>, <c>SquadHost</c>). Un seul thread : celui de la simulation.
    /// </summary>
    public sealed partial class SquadSession
    {
        private readonly BalanceConfig _config;
        private readonly ISquadMatch _match;
        private readonly ISquadRemote _remote;
        private readonly IColocalizationProvider _frame;
        private readonly IWorldGeometry _geometry;
        private readonly List<SquadRobotPose> _squadRobots = new List<SquadRobotPose>();
        private readonly List<SquadRobotView> _robots = new List<SquadRobotView>();
        private readonly List<SquadTeammateView> _teammates = new List<SquadTeammateView>();
        private readonly List<SquadIncomingShot> _incoming = new List<SquadIncomingShot>();
        private readonly List<ShotTarget> _targets = new List<ShotTarget>();
        private readonly Dictionary<uint, (RobotState State, float Seconds)> _states = new Dictionary<uint, (RobotState, float)>();
        private readonly ulong _seed;
        private readonly IRandom _shotRandom;
        private readonly Action<string, bool> _onHostChanged;
        private uint _tick;
        private Vector3 _lastPlayed;
        private Quaternion _lastRotation = Quaternion.Identity;
        private DownedStateMessage _downed;
        private double _downedAt;

        /// <param name="config">Réglages.</param>
        /// <param name="match">Transport de match, déjà entré.</param>
        /// <param name="remote">Interpolation des robots et des coéquipiers.</param>
        /// <param name="frame">Colocalisation : repère local vers celui de l'escouade (identité chez l'hôte d'origine).</param>
        /// <param name="geometry">Géométrie AR locale.</param>
        /// <param name="playerLevel">Niveau du joueur : armes débloquées.</param>
        /// <param name="seed">Graine de la simulation des robots, si ce téléphone devient l'hôte.</param>
        public SquadSession(BalanceConfig config, ISquadMatch match, ISquadRemote remote, IColocalizationProvider frame, IWorldGeometry geometry, int playerLevel, ulong seed)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _match = match ?? throw new ArgumentNullException(nameof(match));
            _remote = remote ?? throw new ArgumentNullException(nameof(remote));
            _frame = frame ?? throw new ArgumentNullException(nameof(frame));
            _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _seed = seed;
            _shotRandom = new SeededRandom(seed, ShotStream);
            Arsenal = new PlayerArsenal(config.Weapons, Math.Max(1, playerLevel));
            _onHostChanged = (host, local) => OnHostChanged(host, local);
            _match.HostChanged += _onHostChanged;
        }

        /// <summary>Flux du hasard des tirs du joueur (dispersion), distinct de celui de la simulation de
        /// l'hôte tirée de la même graine (flux par défaut de <see cref="SeededRandom"/>).</summary>
        public const ulong ShotStream = 0x5851F42D4C957F2DUL;

        /// <summary>Sièges d'une escouade (annexe D : 4 joueurs au plus).</summary>
        public const uint MaxSeats = 4;

        public SquadMatchState State { get; } = new SquadMatchState();

        public PlayerArsenal Arsenal { get; }

        /// <summary>Robots à afficher après le dernier pas, repère local.</summary>
        public IReadOnlyList<SquadRobotView> Robots => _robots;

        /// <summary>Coéquipiers connus, repère local.</summary>
        public IReadOnlyList<SquadTeammateView> Teammates => _teammates;

        /// <summary>Tirs de robots qui visaient ce joueur pendant le dernier pas.</summary>
        public IReadOnlyList<SquadIncomingShot> IncomingShots => _incoming;

        /// <summary>Règle de couverture de la section 4 : aucun robot vivant n'a de ligne dégagée vers la caméra.</summary>
        public bool InCover { get; private set; } = true;

        /// <summary>Tir du joueur pendant le dernier pas, et son résultat.</summary>
        public ShotResult? LastShot { get; private set; }

        /// <summary>Direction de la balle du dernier tir, dispersion comprise, repère local (traçante).</summary>
        public Vector3 LastShotDirection { get; private set; }

        public PlayerStatus OwnStatus => State.StatusOf(_match.LocalSeat);

        /// <summary>Siège du joueur local d'après le transport, 0 s'il est inconnu.</summary>
        public uint LocalSeat => _match.LocalSeat;

        public int Health => State.HealthOf(_match.LocalSeat, _config.Player.MaxHealth);

        /// <summary>Secondes restantes à terre, décomptées localement depuis le dernier <c>DownedState</c> ; 0 sinon.</summary>
        public float DownedSecondsRemaining { get; private set; }

        /// <summary>Relève du joueur local en cours, de 0 à 1, d'après le serveur.</summary>
        public float ReviveProgress => OwnStatus == PlayerStatus.Downed && _downed != null ? _downed.ReviveProgress : 0f;

        /// <summary>Pause du joueur ou de sécurité (section 7), posée avant chaque pas par <c>Game.App</c>.</summary>
        public bool Paused { get; set; }

        /// <summary>Le joueur joue : ni en pause, ni dans un repère non aligné (section 5, étape 6). Sinon il
        /// ne tire pas, et sa pose part avec le statut <c>PAUSED</c> à la dernière position jouée : le
        /// serveur ne lui inflige alors aucun dégât et refuse ses tirs.</summary>
        public bool Playing => !Paused && _frame.State == ColocalizationState.Aligned;

        /// <summary>Statut envoyé au serveur : <c>PAUSED</c> pour un joueur en vie qui ne joue pas.</summary>
        public PlayerStatus SentStatus => !Playing && OwnStatus == PlayerStatus.Alive ? PlayerStatus.Paused : OwnStatus;

        /// <summary>Un pas de simulation (1/30 s) : réception, hôte, robots, couverture, tirs, envoi.</summary>
        /// <param name="dt">Durée du pas, en secondes.</param>
        /// <param name="now">Heure locale (celle de l'interpolation et de l'horloge du match), en secondes.</param>
        /// <param name="camera">Pose de la caméra, repère local du jeu.</param>
        /// <param name="input">Armes : tir, rechargement, changement.</param>
        public void Step(float dt, double now, Pose camera, in WeaponInput input)
        {
            uint seat = _match.LocalSeat;
            while (_match.TryReceive(out ReceivedMatchMessage received))
            {
                _remote.Receive(received.Message, now);
                State.Handle(received.Message, seat);
                ToHost(received.Message);
            }

            TakeHostChange(now);
            CountDown(now, seat);
            TrackCombat(now, seat);
            StepHost(dt, camera);
            CollectRobots(dt, now);
            CollectTeammates(now, seat);
            Vector3 eye = camera.Position;
            InCover = true;
            for (int i = 0; i < _robots.Count && InCover; i++)
            {
                SquadRobotView robot = _robots[i];
                InCover = robot.Pose.State == RobotState.Destroyed || robot.Health == 0
                    || !_geometry.IsLineClear(RobotBody.MuzzleOf(_config.Robots[robot.Type], robot.Pose.Position), eye);
            }

            bool playing = Playing;
            AnswerFire(eye, playing);
            TrackPickups(now, seat, eye, playing);
            if (playing)
            {
                Shoot(dt, camera, input);
                (_lastPlayed, _lastRotation) = (_frame.LocalToSquad(eye), _frame.LocalToSquad(camera).Rotation);
            }
            else
            {
                LastShot = null; // armes figées : ni tir, ni rechargement
            }

            _match.Send(new PlayerStateMessage
            {
                Tick = ++_tick, Position = _lastPlayed, Rotation = _lastRotation,
                Weapon = Arsenal.Equipped, Status = SentStatus, InCover = InCover || !playing,
            });

            // Ordre du README de Game.Net : Send, puis Update (envoi, HostChanged), puis TryReceive au pas
            // suivant. Un changement d'hôte levé ici est pris au pas suivant, après la réception.
            _match.Update();
        }

        private void CountDown(double now, uint seat)
        {
            DownedStateMessage downed = State.Downed.TryGetValue(seat, out DownedStateMessage d) ? d : null;
            if (!ReferenceEquals(downed, _downed))
            {
                (_downed, _downedAt) = (downed, now);
            }

            DownedSecondsRemaining = OwnStatus != PlayerStatus.Downed || _downed == null ? 0f
                : (float)Math.Max(0.0, (_downed.RemainingMs / 1000.0) - (now - _downedAt));
        }

        /// <summary>Le transport ne se libère pas de cet abonnement : à appeler en quittant l'escouade.</summary>
        public void Detach() => _match.HostChanged -= _onHostChanged;

        partial void OnHostChanged(string host, bool local);

        partial void TakeHostChange(double now);

        partial void ToHost(IMatchMessage message);

        partial void StepHost(float dt, Pose camera);

        partial void AddHostRobots(List<SquadRobotPose> results, ref bool hosted);

        /// <summary>Lacet autour de Y d'une rotation, en radians (celui de <c>Interpolation.ToYaw</c>).</summary>
        public static float YawOf(Quaternion rotation)
        {
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, rotation);
            return MathF.Atan2(forward.X, forward.Z);
        }

        public static Quaternion FromYaw(float yaw) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        /// <summary>Section 5 : le téléphone visé teste sa ligne de vue locale et déclare touché ou bloqué.
        /// Un joueur qui ne joue pas (pause, repère non aligné) ne répond pas : le serveur n'inflige aucun
        /// dégât à un joueur <c>PAUSED</c>, et une ligne de vue tirée d'un repère non aligné ne vaudrait
        /// rien. Ses tirs reçus sont oubliés, sans retour (son, flèche).</summary>
        private void AnswerFire(Vector3 eye, bool playing)
        {
            _incoming.Clear();
            while (State.IncomingFire.Count > 0)
            {
                RobotFireIntentMessage intent = State.IncomingFire.Dequeue();
                if (!playing)
                {
                    continue;
                }

                Vector3 muzzle = _frame.SquadToLocal(intent.Muzzle);
                bool blocked = !_geometry.IsLineClear(muzzle, eye);
                _incoming.Add(new SquadIncomingShot(intent.RobotId, muzzle, blocked));
                _match.Send(new DamageReportMessage { RobotId = intent.RobotId, ShotSeq = intent.ShotSeq, Blocked = blocked });
            }
        }

        /// <summary>Tir du joueur, comme en solo (<see cref="PlayerShot.Step"/>) : direction tirée dans le cône
        /// de dispersion de l'arme (zoom et rafale compris) par le hasard de la session, rayon contre sa
        /// géométrie et les robots qu'il voit ; une touche part en <c>ShotClaim</c> avec cette direction
        /// dispersée, le serveur vérifie et applique (section 5).</summary>
        private void Shoot(float dt, Pose camera, in WeaponInput input)
        {
            LastShot = null;
            bool alive = OwnStatus == PlayerStatus.Alive;
            _targets.Clear();
            for (int i = 0; i < _robots.Count && alive; i++)
            {
                SquadRobotView robot = _robots[i];
                bool targetable = robot.Pose.State != RobotState.Destroyed && robot.Health != 0;
                _targets.Add(ShotTarget.FromRobot(robot.Pose.RobotId, robot.Pose.Position, _config.Robots[robot.Type], targetable));
            }

            if (!PlayerShot.Step(Arsenal, dt, alive ? new WeaponInput(input.TriggerHeld, input.TriggerPressed, input.Reload, input.SwitchTo) : default, camera, _shotRandom, _geometry, _targets, out FiredShot fired) || !alive)
            {
                return;
            }

            ShotResult shot = fired.Result;
            LastShot = shot;
            LastShotDirection = fired.Direction;
            if (shot.Kind != ShotHitKind.Robot)
            {
                return;
            }

            Vector3 origin = _frame.LocalToSquad(fired.Origin);
            _match.Send(new ShotClaimMessage
            {
                Weapon = fired.Weapon, Origin = origin, Direction = Vector3.Normalize(_frame.LocalToSquad(fired.Origin + fired.Direction) - origin),
                RobotId = shot.RobotId, WeakPoint = shot.WeakPoint, Distance = shot.Distance,
            });
        }

        /// <summary>Robots de l'hôte (ceux de sa simulation) ou interpolés, mis dans le repère local.</summary>
        private void CollectRobots(float dt, double now)
        {
            _squadRobots.Clear();
            bool hosted = false;
            AddHostRobots(_squadRobots, ref hosted);
            if (!hosted)
            {
                _remote.SampleRobots(now, _squadRobots);
            }

            _robots.Clear();
            for (int i = 0; i < _squadRobots.Count; i++)
            {
                SquadRobotPose squad = _squadRobots[i];
                if (!TryTypeOf(squad.RobotId, out RobotType type))
                {
                    continue;
                }

                Pose local = _frame.SquadToLocal(new Pose(squad.Position, FromYaw(squad.Yaw)));
                float seconds = _states.TryGetValue(squad.RobotId, out var known) && known.State == squad.State ? known.Seconds + dt : 0f;
                _states[squad.RobotId] = (squad.State, seconds);
                int health = State.RobotHealth.TryGetValue(squad.RobotId, out int h) ? h : -1;
                var pose = new SquadRobotPose(squad.RobotId, local.Position, YawOf(local.Rotation), squad.State, squad.TargetSeat, squad.AimProgress);
                _robots.Add(new SquadRobotView(pose, type, seconds, health));
            }
        }

        private void CollectTeammates(double now, uint seat)
        {
            _teammates.Clear();
            for (uint other = 1; other <= MaxSeats; other++)
            {
                if (other != seat && _match.UserOfSeat(other).Length > 0 && _remote.TrySampleTeammate(other, now, out Vector3 camera))
                {
                    _teammates.Add(new SquadTeammateView(other, _frame.SquadToLocal(camera), State.StatusOf(other)));
                }
            }
        }

        private bool TryTypeOf(uint robotId, out RobotType type)
        {
            IReadOnlyList<RobotSpawnData> spawns = State.Wave?.Spawns ?? Array.Empty<RobotSpawnData>();
            for (int i = 0; i < spawns.Count; i++)
            {
                if (spawns[i].RobotId == robotId)
                {
                    type = spawns[i].Type;
                    return true;
                }
            }

            type = default;
            return false;
        }
    }
}
