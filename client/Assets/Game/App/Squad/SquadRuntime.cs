using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.AR;
using Game.AR.Coloc;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Net.Match;
using Game.Presentation;
using UnityEngine.XR.ARFoundation;
using Pose = Game.Core.Contracts.Pose;

namespace Game.App
{
    /// <summary>
    /// L'escouade branchée dans l'application (issue #22, ADR 0011 et 0014) : liens profonds, écran
    /// Escouade, transport de match, colocalisation (QR affiché par l'hôte, suivi d'image chez l'invité)
    /// et <see cref="SquadSession"/> à la place de la simulation solo tant qu'une escouade tourne.
    /// Une instance par application, créée après le consentement avec le backend du serveur.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ PAR UNITY, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class SquadRuntime : ISquadMatchEntry, IDisposable
    {
        private readonly BalanceConfig _config;
        private readonly ArRig _rig;
        private readonly IArWorldSource _world;
        private readonly Uri _server;
        private readonly Func<string> _readToken;
        private readonly int _playerLevel;
        private readonly StopwatchClock _clock = new StopwatchClock();
        private readonly SquadLinkRouter _router = new SquadLinkRouter(new QrPayloadLinkDecoder());
        private readonly DeepLinkSource _links;
        private readonly SquadLinkTarget _target;
        private readonly FixedStepClock _steps = new FixedStepClock(GameSimulation.StepSeconds, 4);
        private readonly InputMapper _input = new InputMapper();
        private readonly DeviceOffsetTable _offsets = new DeviceOffsetTable();
        private readonly List<SquadSeatRow> _rows = new List<SquadSeatRow>();
        private MatchTransport _transport;
        private ProtobufMatchSocket _socket;
        private ColocalizationLink _coloc;
        private HostColocalization _host;
        private ColocalizationSession _guest;
        private HostQrDisplay _qr;
        private AccelerometerFeed _accelerometer;
        private QrImageTracker _tracker;
        private string _shownCode = string.Empty;
        private float _registeredSide;
        private volatile string _token;
        private int _ended;

        /// <param name="readToken">Jeton de la session du serveur (<c>SessionVault</c>), lu sur le fil du jeu :
        /// <c>Game.Net</c> n'expose pas encore de jeton rafraîchi pour le socket.</param>
        public SquadRuntime(BalanceConfig config, IBackend backend, ArRig rig, IArWorldSource world, Uri server, Func<string> readToken, int playerLevel)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _rig = rig ?? throw new ArgumentNullException(nameof(rig));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _server = server ?? throw new ArgumentNullException(nameof(server));
            _readToken = readToken ?? throw new ArgumentNullException(nameof(readToken));
            _playerLevel = playerLevel;
            Screen = new SquadScreen(backend, this);
            _target = new SquadLinkTarget(Screen);
            _links = new DeepLinkSource(url => OpenRequested |= _target.Offer(_router, url));
            Screen.LinkEntered += url => OpenRequested |= _target.Offer(_router, url);
            Screen.AlignmentRequested += StartAlignment;
            Screen.HostingStarted += StartHosting;
            Screen.Left += TearDown;
        }

        public SquadScreen Screen { get; }

        /// <summary>Jeu en escouade ; nul hors escouade (le solo tourne alors).</summary>
        public SquadSession Session { get; private set; }

        /// <summary>Robots à afficher, comme en solo.</summary>
        public RobotViewModel Robots { get; private set; }

        /// <summary>Un lien est arrivé : ouvrir l'écran Escouade. Remis à faux par l'appelant.</summary>
        public bool OpenRequested { get; set; }

        public bool InProgress => Screen.Phase != SquadPhase.Idle;

        /// <summary>Une image, sur le fil du jeu.</summary>
        public void Update(bool consented, double deltaSeconds, in RawInput raw, bool squadScreenShown)
        {
            _token = _readToken();
            _links.Drain();
            OpenRequested |= _target.Show(_router.Update(consented, _target), _router.LastStatus);
            if (Interlocked.Exchange(ref _ended, 0) == 1)
            {
                Screen.OnMatchEnded();
            }

            double now = _clock.ElapsedSeconds;
            IPlayerPose pose = _world.Pose;
            var camera = new Pose(pose.Position, pose.Rotation);
            if (Session != null)
            {
                _input.Frame(raw);
                int steps = _steps.Accumulate(deltaSeconds);
                for (int i = 0; i < steps; i++)
                {
                    PlayerInput step = _input.TakeStep();
                    Session.Step((float)GameSimulation.StepSeconds, now, camera, new WeaponInput(step.TriggerHeld, step.TriggerPressed, step.Reload, step.SwitchTo, step.Zoom));
                    Robots.BeginCapture();
                    foreach (SquadRobotView robot in Session.Robots)
                    {
                        SquadRobotPose p = robot.Pose;
                        Vector3 target = Session.Teammates.Count == 0 || p.TargetSeat == _transport.LocalSeat ? pose.Position : TargetOf(p.TargetSeat, pose.Position);
                        var sample = new RobotSample(p.RobotId, _config.Robots[robot.Type], p.State, p.Position, p.Yaw, p.AimProgress, robot.StateSeconds, robot.Health);
                        Robots.Track(sample, target);
                    }

                    Robots.EndCapture();
                }
            }

            TickColocalization(now, camera, squadScreenShown);
            Screen.Update(_transport?.State == MatchConnectionState.Connected, _host?.AskToHoldStill ?? false, DateTimeOffset.UtcNow);
            if (_guest != null)
            {
                Screen.SetAlignStep(SquadAlignSteps.Of(_guest.Step));
            }

            Screen.SetSeats(Rows());
        }

        /// <summary>Part du pas suivant déjà écoulée, pour interpoler l'affichage.</summary>
        public float Alpha => _steps.Alpha;

        public async Task<bool> EnterAsync(string matchId, bool creator, CancellationToken cancellationToken)
        {
            TearDown();
            _socket = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(_server, _ => Task.FromResult(_token)));
            _transport = new MatchTransport(_socket, _clock);
            _transport.MatchEnded += reason => Interlocked.Exchange(ref _ended, 1);
            try
            {
                await _transport.JoinAsync(matchId, creator, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                TearDown();
                return false;
            }

            _coloc = new ColocalizationLink(_transport, _clock);
            return true;
        }

        public async Task LeaveAsync(CancellationToken cancellationToken)
        {
            if (_transport != null)
            {
                await _transport.LeaveAsync(cancellationToken).ConfigureAwait(true);
            }

            TearDown();
        }

        public void Dispose()
        {
            TearDown();
            _links.Dispose();
        }

        /// <summary>Hôte : identité comme repère de l'escouade, code affiché, accéléromètre.</summary>
        private void StartHosting()
        {
            _host = new HostColocalization(_coloc, _coloc, null);
            _accelerometer = new AccelerometerFeed(_host.Stillness);
            _qr = new HostQrDisplay();
            StartSession(_host);
        }

        /// <summary>Invité : suivi du code de resynchronisation de l'hôte (le seul qu'il sache régénérer).</summary>
        private void StartAlignment()
        {
            double now = _clock.ElapsedSeconds;
            if (_guest == null)
            {
                _guest = new ColocalizationSession(_coloc, _coloc, _coloc);
                // Pas de « ?? » sur un objet Unity : un composant absent n'est pas toujours un vrai null.
                ARTrackedImageManager manager = _rig.Origin.GetComponent<ARTrackedImageManager>();
                if (!manager)
                {
                    manager = _rig.Origin.gameObject.AddComponent<ARTrackedImageManager>();
                }

                _tracker = new QrImageTracker(manager);
                StartSession(_guest);
            }

            _registeredSide = 0f;
            _guest.Start(now);
        }

        private void StartSession(IColocalizationProvider frame)
        {
            var remote = new ColocForwardingRemote(new RemoteEntitiesSquadRemote(), _coloc);
            Session = new SquadSession(_config, new MatchTransportSquadMatch(_transport), remote, frame, _world.Geometry, _playerLevel, (ulong)DateTime.UtcNow.Ticks);
            Robots = new RobotViewModel(_config.Robots);
        }

        private void TickColocalization(double now, Pose camera, bool squadScreenShown)
        {
            _accelerometer?.Tick(now);
            if (_host != null)
            {
                string matchId = squadScreenShown ? Screen.QrMatchId : string.Empty;
                QrPayload payload = matchId.Length == 0 ? default : Screen.ShowsResyncCode ? QrPayload.Resync(matchId) : new QrPayload(matchId, Screen.QrToken);
                string code = matchId.Length == 0 || !payload.TryEncode(out string text) ? string.Empty : text;
                if (code != _shownCode)
                {
                    _shownCode = code;
                    if (code.Length > 0 && payload.TryCreateCode(out QrCode qr) && _qr.TryShow(qr, _offsets.Dpi(UnityEngine.SystemInfo.deviceModel, UnityEngine.Screen.dpi)))
                    {
                        _host.ShowCode(_qr.WidthMetres);
                    }
                    else
                    {
                        _qr.Hide();
                        _host.HideCode();
                    }
                }

                // Le code est centré sur l'écran (HostQrDisplay) : aucun décalage du centre de l'écran au code.
                _host.Tick(now, _world.Pose.IsTracking, camera, _offsets.CameraToScreenCenter(UnityEngine.SystemInfo.deviceModel), Vector2.Zero);
            }

            if (_guest != null && _tracker != null)
            {
                if (_guest.QrSideMetres > 0f && _guest.QrSideMetres != _registeredSide
                    && QrPayload.Resync(Screen.MatchId).TryCreateCode(out QrCode code) && _tracker.TryRegister(code, _guest.QrSideMetres))
                {
                    _registeredSide = _guest.QrSideMetres;
                }

                bool seen = _tracker.TryTakeObservation(out Pose session);
                Pose local = seen && _rig.World.Frame != null ? _rig.World.Frame.ToGame(session) : session;
                _guest.Tick(now, seen, local);
            }
        }

        private List<SquadSeatRow> Rows()
        {
            _rows.Clear();
            for (uint seat = 1; _transport != null && seat <= SquadSession.MaxSeats; seat++)
            {
                string user = _transport.UserOfSeat(seat);
                if (user.Length > 0)
                {
                    _rows.Add(new SquadSeatRow(seat, user == _transport.LocalUserId, user == _transport.HostUserId, _transport.IsSeatConnected(seat)));
                }
            }

            return _rows;
        }

        private Vector3 TargetOf(uint seat, Vector3 fallback)
        {
            foreach (SquadTeammateView mate in Session.Teammates)
            {
                if (mate.Seat == seat)
                {
                    return mate.Camera;
                }
            }

            return fallback;
        }

        private void TearDown()
        {
            Session?.Detach();
            (Session, Robots) = (null, null);
            _qr?.Dispose();
            _tracker?.Dispose();
            _accelerometer?.Dispose();
            _socket?.Dispose();
            (_qr, _tracker, _accelerometer, _socket, _transport, _coloc, _host, _guest) = (null, null, null, null, null, null, null, null);
            _shownCode = string.Empty;
        }

        /// <summary>Chaque message reçu va aussi au canal de colocalisation (<c>ColocSample</c>).</summary>
        private sealed class ColocForwardingRemote : ISquadRemote
        {
            private readonly ISquadRemote _inner;
            private readonly ColocalizationLink _coloc;

            public ColocForwardingRemote(ISquadRemote inner, ColocalizationLink coloc) => (_inner, _coloc) = (inner, coloc);

            public void Receive(IMatchMessage message, double localSeconds)
            {
                _coloc.Receive(message);
                _inner.Receive(message, localSeconds);
            }

            public void HostChanged(double localSeconds) => _inner.HostChanged(localSeconds);

            public int SampleRobots(double localSeconds, List<SquadRobotPose> results) => _inner.SampleRobots(localSeconds, results);

            public bool TrySampleTeammate(uint seat, double localSeconds, out Vector3 position) => _inner.TrySampleTeammate(seat, localSeconds, out position);
        }

        private sealed class StopwatchClock : IClock
        {
            private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();

            public double ElapsedSeconds => _watch.Elapsed.TotalSeconds;
        }
    }
}
