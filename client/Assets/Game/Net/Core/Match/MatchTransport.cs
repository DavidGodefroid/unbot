using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>Valeurs de protocole de la section 5 (pas des réglages de jeu : rien dans balance/).</summary>
    public static class MatchProtocol
    {
        /// <summary>Cadence d'envoi de <c>PlayerState</c> et <c>RobotSnapshot</c> (section 5, « Messages de match »).</summary>
        public const double StateSendHz = 10;

        /// <summary>Durée pendant laquelle le serveur garde la place d'un joueur déconnecté (section 5, « Budget réseau »).</summary>
        public const double SeatHoldSeconds = 30;

        /// <summary>Durée d'un pas du match autoritaire, à 15 Hz (section 5 ; ADR 0010, point 7).</summary>
        public const double ServerStepSeconds = 1.0 / 15;
    }

    /// <summary>
    /// <see cref="IMatchTransport"/> sur un <see cref="IMatchSocket"/> : encodage Protobuf
    /// (<see cref="MatchCodec"/>), cadence d'envoi, file de réception, membres et hôte.
    /// <list type="bullet">
    /// <item>Envoi : la pose du joueur et les robots de l'hôte partent ensemble, au plus à 10 Hz,
    /// dans un <c>ClientFrame</c> (code 20, ADR 0010) ; un état plus récent remplace celui qui
    /// attend. <see cref="Send"/> ne fait que les garder : seul <see cref="Update"/>, à la fin du pas,
    /// les envoie, quel que soit l'ordre dans lequel la simulation les a donnés. Tous les autres
    /// messages partent tout de suite. Formes compactes et variations : voir MatchTransport.Outgoing.cs.</item>
    /// <item>Connexion perdue : reprise pendant 30 s, puis retour solo (MatchTransport.Reconnect.cs).</item>
    /// <item>Réception : un message inconnu ou mal formé est compté dans
    /// <see cref="RejectedMessages"/> et jeté, sans exception.</item>
    /// <item>Thread : <see cref="Send"/>, <see cref="Update"/> et <see cref="TryReceive"/> sur
    /// le thread de la simulation ; les événements du socket arrivent sur un thread quelconque.</item>
    /// </list>
    /// </summary>
    public sealed partial class MatchTransport : IMatchTransport
    {
        private readonly IMatchSocket _socket;
        private readonly IClock _clock;
        private readonly object _gate = new object();
        private readonly ConcurrentQueue<ReceivedMatchMessage> _inbox = new ConcurrentQueue<ReceivedMatchMessage>();
        private readonly HashSet<string> _members = new HashSet<string>(StringComparer.Ordinal);
        private readonly ConcurrentQueue<(string Host, bool Local)> _hostChanges = new ConcurrentQueue<(string, bool)>();
        private (string Host, bool Local) _announcedHost = (string.Empty, false); // dernier changement mis en file
        private PlayerStateMessage _pendingState;
        private IMatchMessage _pendingRobots; // RobotSnapshotMessage ou CompactRobotSnapshotMessage
        private double _due;
        private string _matchId = string.Empty;
        private int _rejected;
        private int _closes; // fermetures du socket vues, y compris pendant une entrée ou une reprise

        public MatchTransport(IMatchSocket socket, IClock clock)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _socket.Received += OnReceived;
            _socket.PresenceChanged += OnPresenceChanged;
            _socket.Closed += OnClosed;
        }

        /// <summary>L'hôte de géométrie a changé : nouvel hôte, et vrai si c'est le joueur local. Levé
        /// par <see cref="Update"/>, sur le thread de la simulation, jamais sur celui du socket.</summary>
        public event Action<string, bool> HostChanged;

        public MatchConnectionState State { get; private set; }

        public string LocalUserId { get; private set; } = string.Empty;

        public string HostUserId { get; private set; } = string.Empty;

        public bool IsLocalHost => State != MatchConnectionState.Disconnected && LocalUserId.Length > 0 && HostUserId == LocalUserId;

        public IReadOnlyCollection<string> MemberUserIds
        {
            get
            {
                lock (_gate)
                {
                    return new List<string>(_members);
                }
            }
        }

        /// <summary>Horloge du match (ADR 0012), estimée à partir des <c>ServerFrame</c> reçues.</summary>
        public MatchClock MatchClock { get; } = new MatchClock();

        /// <summary>Heure du match maintenant (secondes, <c>tick</c> / 15) ; NaN avant la première trame.</summary>
        public double MatchTimeSeconds => MatchClock.ToMatchSeconds(_clock.ElapsedSeconds);

        /// <summary>Messages reçus jetés parce qu'inconnus ou mal formés.</summary>
        public int RejectedMessages => Volatile.Read(ref _rejected);

        public Task JoinAsync(string matchId, CancellationToken cancellationToken) => JoinAsync(matchId, false, cancellationToken);

        /// <param name="localCreatedMatch">Vrai pour le créateur de l'escouade (<c>rpc_create_squad</c>) :
        /// il se tient pour l'hôte si aucun <c>SquadRoster</c> n'a désigné l'hôte avant la réponse à
        /// <c>match_join</c>. Nakama envoie <c>SquadRoster</c> et <c>WaveState</c> AVANT cette réponse
        /// (ordre observé) : tout ce qui sert à les recevoir est remis à zéro avant d'entrer.</param>
        public async Task JoinAsync(string matchId, bool localCreatedMatch, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(matchId))
            {
                throw new ArgumentException("identifiant de match vide", nameof(matchId));
            }

            int closes;
            lock (_gate)
            {
                if (State != MatchConnectionState.Disconnected)
                {
                    throw new InvalidOperationException("déjà dans un match");
                }

                State = MatchConnectionState.Connecting;
                _matchId = matchId;
                closes = _closes;
                LocalUserId = string.Empty;
                _members.Clear();
                ForgetHost();
                ClearPending();
                _due = 0;
                ClearSeats();
                NewConnection(); // avant l'entrée : les messages qui précèdent sa réponse sont de cette connexion
            }

            MatchSocketJoin join;
            try
            {
                await _socket.ConnectAsync(cancellationToken).ConfigureAwait(false);
                join = await _socket.JoinMatchAsync(matchId, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                Reset();
                throw;
            }

            bool lost;
            lock (_gate)
            {
                LocalUserId = join.LocalUserId;
                _members.Add(join.LocalUserId);
                _members.UnionWith(join.PresentUserIds);
                if (localCreatedMatch && HostUserId.Length == 0)
                {
                    HostUserId = join.LocalUserId;
                }

                QueueHostChange(); // LocalUserId connu : l'hôte d'un SquadRoster arrivé avant peut être soi
                // Socket fermé pendant l'entrée : son Closed a été vu hors de Connected.
                lost = closes != _closes || !_socket.IsConnected;
                State = lost ? MatchConnectionState.Reconnecting : MatchConnectionState.Connected;
            }

            if (lost)
            {
                ConnectionLost(_clock.ElapsedSeconds);
            }
        }

        public async Task LeaveAsync(CancellationToken cancellationToken)
        {
            string matchId = _matchId;
            bool wasIn = State != MatchConnectionState.Disconnected;
            Reset();
            if (wasIn)
            {
                await _socket.LeaveMatchAsync(matchId, cancellationToken).ConfigureAwait(false);
            }
        }

        public void Send(IMatchMessage message)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            if (State != MatchConnectionState.Connected)
            {
                return;
            }

            switch (message)
            {
                case PlayerStateMessage state:
                    _pendingState = state;
                    break;
                case RobotSnapshotMessage _:
                case CompactRobotSnapshotMessage _:
                    _pendingRobots = message;
                    break;
                default:
                    Transmit(message);
                    break;
            }
        }

        /// <summary>À appeler à chaque image ou pas de simulation : envoie les états dont le tour est venu.</summary>
        public void Update()
        {
            double now = _clock.ElapsedSeconds;
            if (State == MatchConnectionState.Connected)
            {
                Flush(now);
            }

            UpdateReconnection(now);
            ReleaseHeld(now, false);
            while (_hostChanges.TryDequeue(out (string Host, bool Local) change))
            {
                HostChanged?.Invoke(change.Host, change.Local);
            }

            RaiseSeatChanges();
        }

        /// <summary>Message suivant, dans l'ordre d'arrivée, sauf la fin de groupe (MatchTransport.WaveOrder.cs).</summary>
        public bool TryReceive(out ReceivedMatchMessage received)
        {
            ReleaseHeld(_clock.ElapsedSeconds, false);
            return _inbox.TryDequeue(out received);
        }

        private void Flush(double now)
        {
            const double interval = 1.0 / MatchProtocol.StateSendHz;
            const double epsilon = 1e-6; // une horloge à 30 Hz tombe sur 0,1 s à l'arrondi près
            if ((_pendingState == null && _pendingRobots == null) || now + epsilon < _due)
            {
                return;
            }

            ClientFrameMessage frame = Frame(_pendingState, _pendingRobots);
            ClearPending();
            // Garde la cadence moyenne sans rattraper un retard par une rafale.
            _due = now - _due < interval ? _due + interval : now + interval;
            _socket.Send(_matchId, (long)MatchOpCode.ClientFrame, MatchCodec.Encode(frame));
        }

        private void ClearPending()
        {
            _pendingState = null;
            _pendingRobots = null;
        }

        private void Transmit(IMatchMessage message)
        {
            IMatchMessage wire = Outgoing(message);
            if (wire != null)
            {
                _socket.Send(_matchId, (long)wire.OpCode, MatchCodec.Encode(wire));
            }
        }

        private void OnReceived(MatchSocketData data)
        {
            if (!MatchCodec.TryDecode(data.OpCode, data.Payload, out IMatchMessage message))
            {
                Interlocked.Increment(ref _rejected);
                return;
            }

            if (message is ServerFrameMessage frame)
            {
                MatchClock.AddFrame(frame.Tick, _clock.ElapsedSeconds); // à la réception, avant tout traitement
            }

            Deliver(new ReceivedMatchMessage(data.SenderUserId, Incoming(message)));
        }

        private void OnPresenceChanged(IReadOnlyList<string> joined, IReadOnlyList<string> left)
        {
            lock (_gate)
            {
                foreach (string id in left ?? Array.Empty<string>())
                {
                    if (id != LocalUserId)
                    {
                        _members.Remove(id);
                    }
                }

                _members.UnionWith(joined ?? Array.Empty<string>());
            }
        }

        private void SetHost(string host)
        {
            lock (_gate)
            {
                HostUserId = host ?? string.Empty;
                QueueHostChange();
            }
        }

        /// <summary>Sous <c>_gate</c> : met en file le changement d'hôte s'il y en a un, pour <see cref="Update"/>.</summary>
        private void QueueHostChange()
        {
            if (LocalUserId.Length == 0)
            {
                return; // avant la réponse à match_join : annoncé à l'entrée, avec « local » juste
            }

            (string, bool) current = (HostUserId, LocalUserId.Length > 0 && HostUserId == LocalUserId);
            if (current == _announcedHost)
            {
                return;
            }

            if (current.Item2)
            {
                ForceFullRobots(); // ADR 0008 : tous les robots après une migration d'hôte
            }

            _announcedHost = current;
            _hostChanges.Enqueue(current);
        }

        /// <summary>Sous <c>_gate</c> : hôte inconnu jusqu'au prochain <c>SquadRoster</c>.</summary>
        private void ForgetHost()
        {
            HostUserId = string.Empty;
            QueueHostChange();
        }

        private void Reset()
        {
            lock (_gate)
            {
                State = MatchConnectionState.Disconnected;
                LocalUserId = string.Empty;
                HostUserId = string.Empty;
                _announcedHost = (string.Empty, false);
                while (_hostChanges.TryDequeue(out _))
                {
                }

                _matchId = string.Empty;
                _members.Clear();
                ClearPending();
            }

            StopReconnecting();
        }

        private void OnClosed()
        {
            lock (_gate)
            {
                _closes++;
                if (State != MatchConnectionState.Connected)
                {
                    return; // une entrée ou une reprise en cours le verra par _closes
                }

                State = MatchConnectionState.Reconnecting;
            }

            ConnectionLost(_clock.ElapsedSeconds);
        }
    }
}
