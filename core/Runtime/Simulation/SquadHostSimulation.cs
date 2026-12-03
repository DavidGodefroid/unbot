using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Simulation des robots par l'hôte de géométrie d'une escouade (section 5, ADR 0014, point 4),
    /// sans transport : l'appelant lui passe les messages du serveur et envoie ce qu'elle produit.
    /// Tout est dans le repère de l'escouade, y compris la géométrie fournie. À chaque
    /// <see cref="Step"/> : rapport de scan (<c>SCANNING</c>), placement des robots du groupe pas encore
    /// placés (<c>ENCOUNTER</c>, retenté toutes les <see cref="PlacementRetrySeconds"/>), objets (voir <see cref="ActivePickups"/>), vie recopiée du serveur, un pas de <see cref="RobotSystem"/> au niveau de
    /// menace du groupe, puis <see cref="Poses"/>, <see cref="FireIntents"/> et <see cref="Placement"/>.
    /// Seuls les joueurs connectés sont vus par les robots, et seuls ceux en vie sont visés. Après une
    /// migration, <see cref="Resume"/> reprend les robots de <c>HostMigration.last_snapshot</c>.
    /// Déterministe : même graine et mêmes entrées, mêmes sorties.
    /// </summary>
    public sealed partial class SquadHostSimulation
    {
        private readonly BalanceConfig _config;
        private readonly IWorldGeometry _geometry;
        private readonly SeededRandom _random;
        private readonly List<RobotEvent> _events = new List<RobotEvent>();
        private readonly List<SquadSeatState> _seats = new List<SquadSeatState>();
        private readonly List<RobotPlayerView> _players = new List<RobotPlayerView>();
        private readonly Dictionary<uint, int> _health = new Dictionary<uint, int>();
        private readonly Dictionary<uint, string> _damagedBy = new Dictionary<uint, string>();
        private readonly HashSet<uint> _placed = new HashSet<uint>();
        private readonly List<RobotPoseData> _poses = new List<RobotPoseData>();
        private readonly List<RobotFireIntentMessage> _fireIntents = new List<RobotFireIntentMessage>();
        private WaveStateMessage? _wave;
        private uint _scanReported;

        /// <param name="config">Réglages.</param>
        /// <param name="geometry">Géométrie de l'hôte, exprimée dans le repère de l'escouade.</param>
        /// <param name="hostSeat">Siège de cet hôte : sa caméra passe en premier (placement, égalités).</param>
        /// <param name="seed">Graine de la simulation.</param>
        /// <param name="options">Bornes techniques des robots.</param>
        public SquadHostSimulation(BalanceConfig config, IWorldGeometry geometry, uint hostSeat, ulong seed, RobotSystemOptions? options = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
            HostSeat = hostSeat;
            _random = new SeededRandom(seed);
            Robots = new RobotSystem(config.Robots, _events, options);
            Robots.Prepare(geometry);
        }

        public uint HostSeat { get; }

        public RobotSystem Robots { get; }

        /// <summary>Pas de simulation de l'hôte (30 par seconde), à mettre dans chaque instantané (ADR 0010, point 7).</summary>
        public uint Tick { get; private set; }

        /// <summary>Niveau de menace du groupe en cours (<c>WaveState.threat_level</c>), ou celui par défaut sans lui.</summary>
        public int ThreatLevel { get; private set; }

        /// <summary>Événements des robots du dernier pas, pour la présentation de l'hôte.</summary>
        public IReadOnlyList<RobotEvent> Events => _events;

        /// <summary>Poses de tous les robots après le dernier pas, à envoyer. Les objets servent d'un pas à l'autre.</summary>
        public IReadOnlyList<RobotPoseData> Poses => _poses;

        /// <summary>Tirs des robots du dernier pas, à envoyer. Un tir qui vise l'hôte n'est pas joué ici : le serveur
        /// relaie à l'hôte les tirs acceptés qui le visent, et l'hôte n'y répond, par sa ligne de vue, qu'à leur
        /// réception, comme un coéquipier (ADR 0008, amendement « tirs des robots sur l'hôte »).</summary>
        public IReadOnlyList<RobotFireIntentMessage> FireIntents => _fireIntents;

        /// <summary>Rapport de placement du dernier pas, <c>null</c> s'il n'y en a pas.</summary>
        public PlacementReportMessage? Placement { get; private set; }

        /// <summary>Nouvel état du match. Un nouveau groupe retire tous les robots et oublie leur vie.</summary>
        public void ApplyWave(WaveStateMessage wave)
        {
            _ = wave ?? throw new ArgumentNullException(nameof(wave));
            bool first = _wave == null;
            bool newWave = first || _wave!.Wave != wave.Wave;
            if (newWave)
            {
                Robots.Clear();
                _health.Clear();
                _damagedBy.Clear();
                _placed.Clear();
                _retryWait = 0f;
            }

            _wave = wave;
            ThreatLevel = wave.ThreatLevel > 0 ? (int)Math.Min(wave.ThreatLevel, int.MaxValue) : _config.Spawn.ThreatDefaultWithoutLocation;
            ApplyPickups(wave, first, newWave);
        }

        /// <summary>Un pas de l'hôte.</summary>
        /// <param name="dt">Durée du pas, en secondes.</param>
        /// <param name="seats">Tous les sièges de l'escouade, l'hôte compris.</param>
        public void Step(float dt, IReadOnlyList<SquadSeatState> seats)
        {
            _events.Clear();
            _fireIntents.Clear();
            Placement = null;
            if (_wave == null)
            {
                return;
            }

            SetSeats(seats);
            if (_wave.Phase == MatchPhase.Scanning && _scanReported != _wave.Wave)
            {
                _scanReported = _wave.Wave;
                Placement = new PlacementReportMessage { PlayableAreaM2 = _geometry.PlayableArea };
            }
            else if (_wave.Phase == MatchPhase.Encounter)
            {
                Place(_wave, dt);
            }

            StepPickups(_wave, dt);

            SyncHealth();
            Robots.Tick(dt, _geometry, _players, ThreatLevel, _random);
            for (int n = 0; n < _events.Count; n++)
            {
                RobotEvent e = _events[n];
                if (e.Kind == RobotEventKind.Fired)
                {
                    _fireIntents.Add(new RobotFireIntentMessage { RobotId = e.RobotId, TargetSeat = SeatOf(e.PlayerId), Muzzle = e.Muzzle, ShotSeq = e.ShotSeq });
                }
            }

            Tick++;
            WritePoses();
        }

        /// <summary>Sièges triés, l'hôte d'abord puis par numéro ; joueurs vus par les robots : les connectés.</summary>
        private void SetSeats(IReadOnlyList<SquadSeatState> seats)
        {
            _ = seats ?? throw new ArgumentNullException(nameof(seats));
            _seats.Clear();
            for (int n = 0; n < seats.Count; n++)
            {
                int at = _seats.Count;
                while (at > 0 && Before(seats[n], _seats[at - 1]))
                {
                    at--;
                }

                _seats.Insert(at, seats[n]);
            }

            _players.Clear();
            for (int n = 0; n < _seats.Count; n++)
            {
                SquadSeatState seat = _seats[n];
                if (seat.Connected && !string.IsNullOrEmpty(seat.UserId))
                {
                    _players.Add(new RobotPlayerView(seat.UserId, seat.CameraPosition, seat.Status == PlayerStatus.Alive));
                }
            }
        }

        private bool Before(in SquadSeatState a, in SquadSeatState b)
        {
            return (a.Seat == HostSeat) != (b.Seat == HostSeat) ? a.Seat == HostSeat : a.Seat < b.Seat;
        }

        private void WritePoses()
        {
            int count = Robots.Robots.Count;
            while (_poses.Count < count)
            {
                _poses.Add(new RobotPoseData());
            }

            if (_poses.Count > count)
            {
                _poses.RemoveRange(count, _poses.Count - count);
            }

            for (int n = 0; n < count; n++)
            {
                Robot robot = Robots.Robots[n];
                RobotPoseData pose = _poses[n];
                pose.RobotId = robot.Id;
                pose.Position = robot.Position;
                pose.Yaw = robot.Yaw;
                pose.State = robot.State;
                pose.TargetUserId = robot.TargetPlayerId ?? string.Empty;
                pose.TargetSeat = SeatOf(robot.TargetPlayerId);
                pose.AimProgress = robot.AimProgress;
            }
        }

        private uint SeatOf(string? userId)
        {
            for (int n = 0; userId != null && n < _seats.Count; n++)
            {
                if (string.Equals(_seats[n].UserId, userId, StringComparison.Ordinal))
                {
                    return _seats[n].Seat;
                }
            }

            return 0;
        }

        partial void SyncHealth();

        partial void Place(WaveStateMessage wave, float dt);
    }
}
