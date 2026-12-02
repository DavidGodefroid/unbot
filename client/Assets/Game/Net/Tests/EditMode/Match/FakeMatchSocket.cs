using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net.Match;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Socket de match en mémoire : garde ce qui est envoyé, laisse le test injecter réceptions,
    /// présences et coupures, et décider du sort de chaque connexion et de chaque entrée.
    /// </summary>
    internal sealed class FakeMatchSocket : IMatchSocket
    {
        private readonly object _gate = new object();
        private readonly List<(long OpCode, byte[] Payload)> _sent = new List<(long, byte[])>();
        private readonly List<string> _leaves = new List<string>();

        public FakeMatchSocket(string localUserId = "moi", params string[] present)
        {
            LocalUserId = localUserId;
            Present = new List<string>(present);
        }

        public event Action<MatchSocketData> Received;

        public event Action<IReadOnlyList<string>, IReadOnlyList<string>> PresenceChanged;

        public event Action Closed;

        public string LocalUserId { get; }

        public List<string> Present { get; }

        public bool IsConnected { get; private set; }

        /// <summary>Faux : la prochaine connexion échoue (réseau absent).</summary>
        public bool CanConnect { get; set; } = true;

        /// <summary>Faux : la prochaine entrée dans le match est refusée (place perdue, match fermé).</summary>
        public bool CanJoin { get; set; } = true;

        public int Connects { get; private set; }

        public List<string> Joins { get; } = new List<string>();

        /// <summary>Matchs quittés ; lu par les tests pendant qu'un essai de reprise peut en ajouter.</summary>
        public IReadOnlyList<string> Leaves
        {
            get
            {
                lock (_gate)
                {
                    return _leaves.ToArray();
                }
            }
        }

        public IReadOnlyList<(long OpCode, byte[] Payload)> Sent
        {
            get
            {
                lock (_gate)
                {
                    return _sent.ToArray();
                }
            }
        }

        public List<IMatchMessage> SentMessages()
        {
            var messages = new List<IMatchMessage>();
            foreach ((long op, byte[] payload) in Sent)
            {
                MatchCodec.TryDecode(op, payload, out IMatchMessage m);
                messages.Add(m);
            }

            return messages;
        }

        /// <summary>Les ClientFrame envoyées (code 20), dans l'ordre.</summary>
        public List<ClientFrameMessage> SentFrames() => SentMessages().OfType<ClientFrameMessage>().ToList();

        public Task ConnectAsync(CancellationToken cancellationToken)
        {
            Connects++;
            if (!CanConnect)
            {
                return Task.FromException(new InvalidOperationException("réseau absent"));
            }

            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task<MatchSocketJoin> JoinMatchAsync(string matchId, CancellationToken cancellationToken)
        {
            Joins.Add(matchId);
            if (!IsConnected || !CanJoin)
            {
                return Task.FromException<MatchSocketJoin>(new InvalidOperationException("entrée refusée"));
            }

            foreach (IMatchMessage early in BeforeJoinReply)
            {
                Receive(early); // Nakama 3.42.0 : SquadRoster et WaveState précèdent la réponse à match_join
            }

            var join = new MatchSocketJoin(LocalUserId, Present.ToArray());
            return HeldJoin == null ? Task.FromResult(join) : HeldJoin.Task.ContinueWith(_ => join, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        /// <summary>Messages que le faux serveur envoie à chaque entrée, avant sa réponse.</summary>
        public List<IMatchMessage> BeforeJoinReply { get; } = new List<IMatchMessage>();

        /// <summary>Non null : l'entrée dans le match attend que le test complète cette source ; la suite de
        /// l'essai s'exécute alors dans SetResult, sur le thread du test.</summary>
        public TaskCompletionSource<bool> HeldJoin { get; set; }

        public Task LeaveMatchAsync(string matchId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _leaves.Add(matchId);
            }

            return Task.CompletedTask;
        }

        public void Send(string matchId, long opCode, byte[] payload)
        {
            lock (_gate)
            {
                _sent.Add((opCode, payload));
            }
        }

        public void Receive(long opCode, byte[] payload, string sender = "") => Received?.Invoke(new MatchSocketData(opCode, payload, sender));

        public void Receive(IMatchMessage message, string sender = "") => Receive((long)message.OpCode, MatchCodec.Encode(message), sender);

        public void Presence(string[] joined, string[] left) => PresenceChanged?.Invoke(joined, left);

        /// <summary>Coupe la connexion, comme une perte de réseau.</summary>
        public void Drop()
        {
            IsConnected = false;
            Closed?.Invoke();
        }

        public void ClearSent()
        {
            lock (_gate)
            {
                _sent.Clear();
            }
        }
    }
}
