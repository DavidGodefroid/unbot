using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Net.Match
{
    /// <summary>Refus du serveur temps réel (<c>rtapi.Error</c>) en réponse à une requête.</summary>
    public sealed class RealtimeErrorException : Exception
    {
        public RealtimeErrorException(int code, string message)
            : base("Nakama a refusé la requête (" + code + ") : " + message)
        {
            Code = code;
        }

        /// <summary><c>rtapi.Error.Code</c> : 4 match introuvable, 5 entrée refusée par le match.</summary>
        public int Code { get; }
    }

    /// <summary>
    /// <see cref="IMatchSocket"/> Protobuf écrit par nous (ADR 0010, point 1) : socket temps réel de
    /// Nakama 3.42.0 en enveloppes <see cref="RealtimeEnvelope"/> sur une <see cref="RealtimeConnection"/>.
    /// Le SDK Nakama reste utilisé pour la session : il fournit le jeton à <see cref="Connector"/>.
    /// Chaque <see cref="ConnectAsync"/> ouvre une connexion neuve (la reprise en a besoin).
    /// <c>match_join</c> et <c>match_leave</c> sont corrélés par <c>cid</c> ; un refus lève
    /// <see cref="RealtimeErrorException"/>, une connexion perdue <see cref="IOException"/>, l'absence
    /// de réponse <see cref="TimeoutException"/> au bout de <see cref="ReplyTimeout"/>. Seules les
    /// données et présences du match demandé sont transmises (ProtobufMatchSocket.Receive.cs), dès
    /// l'envoi de <c>match_join</c> : celles qui précèdent sa réponse en font partie.
    /// </summary>
    public sealed partial class ProtobufMatchSocket : IDisposable
    {
        private readonly Func<CancellationToken, Task<WebSocket>> _connect;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<RealtimeMessage>> _pending =
            new ConcurrentDictionary<string, TaskCompletionSource<RealtimeMessage>>(StringComparer.Ordinal);

        private RealtimeConnection _current;
        private string _matchId = string.Empty;
        private int _cid;
        private int _malformed;
        private int _handlerErrors;

        /// <param name="connect">Ouvre une WebSocket connectée : <see cref="Connector"/> en production.</param>
        public ProtobufMatchSocket(Func<CancellationToken, Task<WebSocket>> connect)
        {
            _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        }

        public event Action Closed;

        public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(10);

        public bool IsConnected => Volatile.Read(ref _current)?.IsOpen ?? false;

        /// <summary>Enveloppes binaires reçues illisibles, jetées.</summary>
        public int MalformedEnvelopes => Volatile.Read(ref _malformed);

        /// <summary>Exceptions levées par les abonnés de <see cref="Received"/>, <see cref="PresenceChanged"/>
        /// et <see cref="Closed"/> : attrapées et comptées, la lecture continue.</summary>
        public int HandlerErrors => Volatile.Read(ref _handlerErrors);

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            if (IsConnected)
            {
                return;
            }

            var connection = new RealtimeConnection(await _connect(cancellationToken).ConfigureAwait(false));
            connection.MessageReceived += (buffer, count) => Guarded(() => Dispatch(buffer, count));
            connection.Closed += () => Guarded(() => OnClosed(connection));
            Interlocked.Exchange(ref _current, connection)?.Dispose();
            connection.Start();
        }

        public async Task<MatchSocketJoin> JoinMatchAsync(string matchId, CancellationToken cancellationToken)
        {
            // Avant la requête : Nakama 3.42.0 envoie les premiers messages du match (SquadRoster,
            // WaveState) AVANT la réponse à match_join (ordre observé contre le module de l'ADR 0010).
            Volatile.Write(ref _matchId, matchId ?? string.Empty);
            string cid = NextCid();
            RealtimeMessage reply;
            try
            {
                reply = await Request(cid, RealtimeEnvelope.MatchJoin(cid, matchId), cancellationToken).ConfigureAwait(false);
                if (reply.Kind != RealtimeKind.Match)
                {
                    throw new IOException("réponse inattendue à match_join : " + reply.Kind);
                }
            }
            catch
            {
                Interlocked.CompareExchange(ref _matchId, string.Empty, matchId);
                throw;
            }

            string self = reply.SelfUserId;
            return new MatchSocketJoin(self, reply.Joins.Where(id => id != self).Distinct().ToArray());
        }

        public async Task LeaveMatchAsync(string matchId, CancellationToken cancellationToken)
        {
            Volatile.Write(ref _matchId, string.Empty);
            if (IsConnected)
            {
                string cid = NextCid();
                await Request(cid, RealtimeEnvelope.MatchLeave(cid, matchId), cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Met un <c>match_data_send</c> en file ; sans effet hors connexion. <c>reliable</c> reste
        /// faux : sans effet sur une WebSocket (ADR 0010), il coûterait 2 octets.</summary>
        public void Send(string matchId, long opCode, byte[] payload) =>
            Volatile.Read(ref _current)?.Enqueue(RealtimeEnvelope.MatchDataSend(matchId, opCode, payload, false));

        /// <summary>Ferme proprement la connexion courante ; <see cref="Closed"/> est levé.</summary>
        public Task CloseAsync(CancellationToken cancellationToken) =>
            Volatile.Read(ref _current)?.CloseAsync(cancellationToken) ?? Task.CompletedTask;

        public void Dispose() => Volatile.Read(ref _current)?.Dispose();

        private void Guarded(Action action)
        {
            try
            {
                action();
            }
#pragma warning disable CA1031 // un abonné fautif ne doit ni arrêter la lecture ni empêcher la fermeture
            catch (Exception)
#pragma warning restore CA1031
            {
                Interlocked.Increment(ref _handlerErrors);
            }
        }

        private string NextCid() => Interlocked.Increment(ref _cid).ToString(System.Globalization.CultureInfo.InvariantCulture);

        private async Task<RealtimeMessage> Request(string cid, byte[] envelope, CancellationToken cancellationToken)
        {
            RealtimeConnection connection = Volatile.Read(ref _current);
            if (connection == null || !connection.IsOpen)
            {
                throw new IOException("socket temps réel non connecté");
            }

            var reply = new TaskCompletionSource<RealtimeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[cid] = reply;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (timeout.Token.Register(() => _ = cancellationToken.IsCancellationRequested
                ? reply.TrySetCanceled(cancellationToken)
                : reply.TrySetException(new TimeoutException("pas de réponse du serveur temps réel (cid " + cid + ")"))))
            {
                timeout.CancelAfter(ReplyTimeout);
                connection.Enqueue(envelope);
                if (!connection.IsOpen)
                {
                    reply.TrySetException(new IOException("socket temps réel fermé"));
                }

                try
                {
                    RealtimeMessage m = await reply.Task.ConfigureAwait(false);
                    return m.Kind == RealtimeKind.Error ? throw new RealtimeErrorException(m.ErrorCode, m.ErrorMessage) : m;
                }
                finally
                {
                    _pending.TryRemove(cid, out _);
                }
            }
        }

        private void Dispatch(byte[] buffer, int count)
        {
            if (!RealtimeEnvelope.TryDecode(buffer, count, out RealtimeMessage m))
            {
                Interlocked.Increment(ref _malformed);
                return;
            }

            if (m.Cid.Length > 0 && _pending.TryRemove(m.Cid, out TaskCompletionSource<RealtimeMessage> reply))
            {
                reply.TrySetResult(m);
                return;
            }

            OnMessage(m);
        }

        /// <summary>Message sans réponse attendue : données, présences, erreurs (ProtobufMatchSocket.Receive.cs).</summary>
        partial void OnMessage(RealtimeMessage m);

        private void OnClosed(RealtimeConnection connection)
        {
            if (Volatile.Read(ref _current) == connection)
            {
                foreach (TaskCompletionSource<RealtimeMessage> pending in _pending.Values)
                {
                    pending.TrySetException(new IOException("socket temps réel fermé"));
                }
            }

            Closed?.Invoke();
        }
    }
}
