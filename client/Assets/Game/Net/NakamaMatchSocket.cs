using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Match;
using Nakama;

namespace Game.Net
{
    /// <summary>
    /// <see cref="IMatchSocket"/> sur le socket temps réel du SDK Nakama 3.23.0. ÉCRIT SANS
    /// ÉDITEUR, NON COMPILÉ PAR UNITY ; compilé hors Unity contre le paquet NuGet NakamaClient
    /// 3.23.0 (même code .NET que le SDK Unity, voir client/README.md).
    /// API lues dans les sources de nakama-dotnet au tag v3.23.0 :
    /// <c>ISocket.ConnectAsync(ISession, bool, int, string)</c>, <c>IsConnected</c>,
    /// <c>JoinMatchAsync(string, IDictionary)</c> rendant <c>IMatch</c> (<c>Id</c>, <c>Self</c>,
    /// <c>Presences</c>), <c>LeaveMatchAsync(string)</c>,
    /// <c>SendMatchStateAsync(string, long, byte[], IEnumerable&lt;IUserPresence&gt;)</c>,
    /// événements <c>ReceivedMatchState</c> (<c>IMatchState</c> : <c>MatchId</c>, <c>OpCode</c>,
    /// <c>State</c>, <c>UserPresence</c>), <c>ReceivedMatchPresence</c> (<c>Joins</c>, <c>Leaves</c>)
    /// et <c>Closed</c> (<c>Action&lt;string&gt;</c>). Dans Unity, créer le socket par
    /// <c>client.NewSocket(true)</c> (nakama-unity v3.23.0, <c>ClientExtensions</c>) pour recevoir
    /// les événements sur le thread principal ; <see cref="MatchTransport"/> accepte aussi un autre thread.
    /// NON CONFIRMÉ : qu'un même <c>Socket</c> fermé puisse être rouvert par <c>ConnectAsync</c>
    /// (la reprise le fait) ; à vérifier sur appareil, sinon fournir un socket neuf à chaque essai.
    /// </summary>
    public sealed class NakamaMatchSocket : IMatchSocket
    {
        private readonly ISocket _socket;
        private readonly Func<CancellationToken, Task<ISession>> _session;
        private string _matchId = string.Empty;

        /// <param name="socket">Socket du SDK, créé une fois.</param>
        /// <param name="session">Session valide (rafraîchie au besoin) au moment de (re)connecter.</param>
        public NakamaMatchSocket(ISocket socket, Func<CancellationToken, Task<ISession>> session)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _socket.ReceivedMatchState += OnMatchState;
            _socket.ReceivedMatchPresence += OnMatchPresence;
            _socket.Closed += _ => Closed?.Invoke();
        }

        public event Action<MatchSocketData> Received;

        public event Action<IReadOnlyList<string>, IReadOnlyList<string>> PresenceChanged;

        public event Action Closed;

        public bool IsConnected => _socket.IsConnected;

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            if (_socket.IsConnected)
            {
                return;
            }

            ISession session = await _session(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await _socket.ConnectAsync(session, false, Socket.DefaultConnectTimeout).ConfigureAwait(false);
        }

        public async Task<MatchSocketJoin> JoinMatchAsync(string matchId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IMatch match = await _socket.JoinMatchAsync(matchId).ConfigureAwait(false);
            string self = match.Self?.UserId ?? string.Empty;
            _matchId = match.Id ?? matchId;
            string[] present = match.Presences.Select(p => p.UserId).Where(id => id != self).Distinct().ToArray();
            return new MatchSocketJoin(self, present);
        }

        public Task LeaveMatchAsync(string matchId, CancellationToken cancellationToken)
        {
            _matchId = string.Empty;
            return _socket.IsConnected ? _socket.LeaveMatchAsync(matchId) : Task.CompletedTask;
        }

        public void Send(string matchId, long opCode, byte[] payload)
        {
            // Une erreur d'envoi accompagne une connexion perdue, que Closed signale déjà.
            _ = _socket.SendMatchStateAsync(matchId, opCode, payload).ContinueWith(
                t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        private void OnMatchState(IMatchState state)
        {
            if (state.MatchId == _matchId)
            {
                Received?.Invoke(new MatchSocketData(state.OpCode, state.State, state.UserPresence?.UserId));
            }
        }

        private void OnMatchPresence(IMatchPresenceEvent presence)
        {
            if (presence.MatchId == _matchId)
            {
                PresenceChanged?.Invoke(
                    presence.Joins.Select(p => p.UserId).ToArray(),
                    presence.Leaves.Select(p => p.UserId).ToArray());
            }
        }
    }
}
