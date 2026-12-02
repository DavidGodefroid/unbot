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
    /// Jeton de session pour le socket temps réel, demandé à chaque connexion et reprise.
    /// <c>Game.Net</c> ajoute <c>SessionTokenSource</c> (jeton renouvelé avant expiration, PR #519 et #520,
    /// pas encore fusionnées) : une fois fusionnée, une implémentation de cette interface lui délègue
    /// (<c>nakamaRpcTransport.SessionTokens.GetAsync</c>) et <see cref="VaultSessionTokens"/> disparaît.
    /// </summary>
    public interface ISquadSessionTokens
    {
        Task<string> GetAsync(CancellationToken cancellationToken);
    }

    /// <summary>Repli actuel : le dernier jeton gardé par <c>SessionVault</c>, relu sur le fil du jeu
    /// (<c>PlayerPrefs</c>) par <see cref="Refresh"/> ; périmé si aucun RPC ne l'a renouvelé.</summary>
    public sealed class VaultSessionTokens : ISquadSessionTokens
    {
        private readonly Func<string> _read;
        private volatile string _token = string.Empty;

        public VaultSessionTokens(Func<string> read) => _read = read ?? throw new ArgumentNullException(nameof(read));

        /// <summary>Sur le fil du jeu, à chaque image.</summary>
        public void Refresh() => _token = _read() ?? string.Empty;

        public Task<string> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_token);
    }

    /// <summary>
    /// L'escouade branchée dans l'application (issue #22, ADR 0011, 0014 et 0015) : écran Escouade,
    /// transport de match, colocalisation (QR affiché par l'hôte courant, suivi d'image chez l'invité),
    /// <see cref="SquadSession"/> à la place de la simulation solo, sécurité et HUD d'escouade
    /// (<see cref="SquadSafety"/>). Les liens profonds arrivent par <see cref="Target"/> (routeur tenu par
    /// <c>AppBootstrap</c>). Une instance par session de jeu, créée après le consentement avec le
    /// backend du serveur ; libérée quand une autre la remplace.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ PAR UNITY, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class SquadRuntime : ISquadMatchEntry, IDisposable
    {
        private readonly BalanceConfig _config;
        private readonly ArRig _rig;
        private readonly IArWorldSource _world;
        private readonly Uri _server;
        private readonly ISquadSessionTokens _tokens;
        private readonly PresentationSettings _settings;
        private readonly int _playerLevel;
        private readonly StopwatchClock _clock = new StopwatchClock();
        private readonly FixedStepClock _steps = new FixedStepClock(GameSimulation.StepSeconds, 4);
        private readonly InputMapper _input = new InputMapper();
        private readonly DeviceOffsetTable _offsets = new DeviceOffsetTable();
        private readonly List<SquadSeatRow> _rows = new List<SquadSeatRow>();
        private MatchTransport _transport;
        private ProtobufMatchSocket _socket;
        private ColocalizationLink _coloc;
        private SquadFrameSwitch _frame;
        private HostColocalization _host;
        private ColocalizationSession _guest;
        private HostQrDisplay _qr;
        private AccelerometerFeed _accelerometer;
        private QrImageTracker _tracker;
        private string _shownCode = string.Empty;
        private float _registeredSide;
        private int _ended;

        public SquadRuntime(BalanceConfig config, IBackend backend, ArRig rig, IArWorldSource world, Uri server, ISquadSessionTokens tokens, PresentationSettings settings, int playerLevel)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _rig = rig ?? throw new ArgumentNullException(nameof(rig));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _server = server ?? throw new ArgumentNullException(nameof(server));
            _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _playerLevel = playerLevel;
            Screen = new SquadScreen(backend, this);
            Target = new SquadLinkTarget(Screen);
            Screen.AlignmentRequested += StartAlignment;
            Screen.HostingStarted += StartHosting;
            Screen.HostRoleChanged += OnHostRole;
            Screen.Left += TearDown;
            Markers = new SquadMarkers(settings);
        }

        public SquadScreen Screen { get; }

        /// <summary>Cible des liens profonds (routeur de <c>AppBootstrap</c>).</summary>
        public SquadLinkTarget Target { get; }

        /// <summary>Jeu en escouade ; nul hors escouade (le solo tourne alors).</summary>
        public SquadSession Session { get; private set; }

        /// <summary>Pauses, rappel de pause et HUD pendant l'escouade ; nul hors escouade.</summary>
        public SquadSafety Safety { get; private set; }

        /// <summary>Marqueurs des coéquipiers.</summary>
        public SquadMarkers Markers { get; }

        /// <summary>Flèches de menace : aucune en escouade pour l'instant (robots interpolés, pas de visée lue).</summary>
        public ThreatIndicators Threats => _threats ??= new ThreatIndicators(_settings);

        private ThreatIndicators _threats;

        /// <summary>Robots à afficher, comme en solo.</summary>
        public RobotViewModel Robots { get; private set; }

        /// <summary>Un lien est arrivé : ouvrir l'écran Escouade. Remis à faux par l'appelant.</summary>
        public bool OpenRequested { get; set; }

        public bool InProgress => Screen.Phase != SquadPhase.Idle;

        /// <summary>Temps de jeu de la dernière image pour animer les robots : zéro en pause.</summary>
        public float AnimationSeconds { get; private set; }

        /// <summary>Une image, sur le fil du jeu.</summary>
        public void Update(double deltaSeconds, in RawInput raw, ViewFrustum frustum, bool squadScreenShown)
        {
            (_tokens as VaultSessionTokens)?.Refresh();
            if (Interlocked.Exchange(ref _ended, 0) == 1)
            {
                Screen.OnMatchEnded();
            }

            double now = _clock.ElapsedSeconds;
            IPlayerPose pose = _world.Pose;
            var camera = new Pose(pose.Position, pose.Rotation);
            AnimationSeconds = 0f;
            if (Session != null)
            {
                // Sécurité d'abord : une pause prise à cette image vaut pour ses pas.
                Safety.Tick(deltaSeconds, frustum.VerticalFovDegrees);
                Session.Paused = Safety.Paused;
                if (Safety.Paused)
                {
                    _input.ClearEdges();
                }
                else
                {
                    _input.Frame(raw);
                    AnimationSeconds = double.IsNaN(deltaSeconds) ? 0f : (float)Math.Max(0d, deltaSeconds);
                }

                // Le transport est vidé et envoyé à chaque pas, pause comprise (SquadSession.Step).
                int steps = _steps.Accumulate(deltaSeconds);
                for (int i = 0; i < steps; i++)
                {
                    PlayerInput step = _input.TakeStep();
                    Session.Step((float)GameSimulation.StepSeconds, now, camera, new WeaponInput(step.TriggerHeld, step.TriggerPressed, step.Reload, step.SwitchTo, step.Zoom));
                    CaptureRobots(pose.Position);
                }

                Markers.Update(((SquadHudSource)Safety.Hud.Squad).Mates, pose.Position, pose.Rotation, frustum);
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
            _socket = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(_server, _tokens.GetAsync));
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
            Screen.AlignmentRequested -= StartAlignment;
            Screen.HostingStarted -= StartHosting;
            Screen.HostRoleChanged -= OnHostRole;
            Screen.Left -= TearDown;
            TearDown();
        }

        /// <summary>Créateur : son repère est celui de l'escouade (identité), code affiché.</summary>
        private void StartHosting()
        {
            ShowCodes();
            StartSession(_host);
        }

        /// <summary>Hôte courant (créateur, ou membre promu après une migration, ADR 0015 point 3) :
        /// affichage du code, accéléromètre. Le code est posé dans le repère de l'escouade.</summary>
        private void ShowCodes()
        {
            _host ??= new HostColocalization(_coloc, _coloc, null);
            _accelerometer ??= new AccelerometerFeed(_host.Stillness);
            _qr ??= new HostQrDisplay();
            _shownCode = string.Empty;
        }

        /// <summary>L'écran a suivi le serveur : promu, ce téléphone affiche les codes ; destitué, il
        /// cesse (son repère, identité ou colocalisation, reste celui de l'escouade).</summary>
        private void OnHostRole(bool local)
        {
            if (local)
            {
                ShowCodes();
                return;
            }

            _qr?.Hide();
            _qr?.Dispose();
            _accelerometer?.Dispose();
            (_qr, _accelerometer, _shownCode) = (null, null, string.Empty);
            _host?.HideCode();
            _host = null;
        }

        /// <summary>Invité, ou membre qui se réaligne : suivi du code de resynchronisation de l'hôte.</summary>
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
                if (Session == null)
                {
                    StartSession(_guest);
                }
                else
                {
                    _frame.SwitchTo(_guest); // l'hôte d'origine destitué garde l'identité jusqu'à l'alignement
                }
            }

            _registeredSide = 0f;
            _guest.Start(now);
        }

        private void StartSession(IColocalizationProvider frame)
        {
            _frame = new SquadFrameSwitch(frame);
            var remote = new ColocForwardingRemote(new RemoteEntitiesSquadRemote(), _coloc);
            Session = new SquadSession(_config, new MatchTransportSquadMatch(_transport), remote, _frame, _world.Geometry, _playerLevel, (ulong)DateTime.UtcNow.Ticks);
            Safety = new SquadSafety(_config, _world.Geometry, _world.Pose, _settings);
            Safety.Hud.Squad = new SquadHudSource(_config, Session);
            Robots = new RobotViewModel(_config.Robots);
        }

        private void CaptureRobots(Vector3 eye)
        {
            Robots.BeginCapture();
            foreach (SquadRobotView robot in Session.Robots)
            {
                SquadRobotPose p = robot.Pose;
                Vector3 target = Session.Teammates.Count == 0 || p.TargetSeat == Session.LocalSeat ? eye : TargetOf(p.TargetSeat, eye);
                var sample = new RobotSample(p.RobotId, _config.Robots[robot.Type], p.State, p.Position, p.Yaw, p.AimProgress, robot.StateSeconds, robot.Health);
                Robots.Track(sample, target);
            }

            Robots.EndCapture();
        }

        private void TickColocalization(double now, Pose camera, bool squadScreenShown)
        {
            _accelerometer?.Tick(now);
            if (_host != null && _frame != null)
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
                // Caméra dans le repère de l'escouade : l'identité chez le créateur, la colocalisation chez
                // un membre promu (ADR 0015, point 3).
                _host.Tick(now, _world.Pose.IsTracking, _frame.LocalToSquad(camera), _offsets.CameraToScreenCenter(UnityEngine.SystemInfo.deviceModel), Vector2.Zero);
            }

            if (_guest != null && _tracker != null && _host == null)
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
                    string name = Session?.State.NameOf(seat) ?? string.Empty;
                    _rows.Add(new SquadSeatRow(seat, user == _transport.LocalUserId, user == _transport.HostUserId, _transport.IsSeatConnected(seat), name));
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
            (Session, Safety, Robots, _frame) = (null, null, null, null);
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
