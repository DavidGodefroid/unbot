using System;
using System.Collections.Generic;
using System.Threading;

namespace Game.Net.Match
{
    /// <summary>Réception de <see cref="ProtobufMatchSocket"/> : données et présences du match rejoint, erreurs sans <c>cid</c>.</summary>
    public sealed partial class ProtobufMatchSocket : IMatchSocket
    {
        private int _serverErrors;
        private int _lastErrorCode = -1;

        public event Action<MatchSocketData> Received;

        public event Action<IReadOnlyList<string>, IReadOnlyList<string>> PresenceChanged;

        /// <summary>Erreurs sans <c>cid</c> reçues du serveur : Nakama 3.42.0 en envoie une, sans fermer
        /// le socket, pour un <c>match_data_send</c> refusé (identifiant de match invalide).</summary>
        public int ServerErrors => Volatile.Read(ref _serverErrors);

        /// <summary><c>rtapi.Error.Code</c> de la dernière de ces erreurs, −1 sans erreur.</summary>
        public int LastServerErrorCode => Volatile.Read(ref _lastErrorCode);

        partial void OnMessage(RealtimeMessage m)
        {
            if (m.Kind == RealtimeKind.Error)
            {
                Volatile.Write(ref _lastErrorCode, m.ErrorCode);
                Interlocked.Increment(ref _serverErrors);
                return;
            }

            string matchId = Volatile.Read(ref _matchId);
            if (matchId.Length == 0 || m.MatchId != matchId)
            {
                return;
            }

            if (m.Kind == RealtimeKind.MatchData)
            {
                Received?.Invoke(new MatchSocketData(m.OpCode, m.Data, m.SenderUserId));
            }
            else if (m.Kind == RealtimeKind.MatchPresenceEvent)
            {
                PresenceChanged?.Invoke(m.Joins.ToArray(), m.Leaves.ToArray());
            }
        }
    }
}
