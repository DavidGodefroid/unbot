using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Net.Match
{
    /// <summary>Un message brut reçu sur le socket de match.</summary>
    public readonly struct MatchSocketData
    {
        public MatchSocketData(long opCode, byte[] payload, string senderUserId)
        {
            OpCode = opCode;
            Payload = payload;
            SenderUserId = senderUserId ?? string.Empty;
        }

        public long OpCode { get; }

        public byte[] Payload { get; }

        /// <summary>Vide quand le message vient du match autoritaire lui-même (presque toujours).</summary>
        public string SenderUserId { get; }
    }

    /// <summary>Résultat de l'entrée dans un match.</summary>
    public sealed class MatchSocketJoin
    {
        public MatchSocketJoin(string localUserId, IReadOnlyList<string> presentUserIds)
        {
            LocalUserId = localUserId ?? string.Empty;
            PresentUserIds = presentUserIds ?? Array.Empty<string>();
        }

        public string LocalUserId { get; }

        /// <summary>Membres déjà présents, sans le joueur local.</summary>
        public IReadOnlyList<string> PresentUserIds { get; }
    }

    /// <summary>
    /// Le strict nécessaire d'un socket de match : ce que <see cref="MatchTransport"/> utilise
    /// du socket Nakama. Implémenté par <c>NakamaMatchSocket</c> (racine de Net/, SDK Nakama)
    /// et par un faux socket en mémoire dans les tests. Les événements peuvent être levés sur
    /// n'importe quel thread.
    /// </summary>
    public interface IMatchSocket
    {
        bool IsConnected { get; }

        /// <summary>Message de match reçu.</summary>
        event Action<MatchSocketData> Received;

        /// <summary>Membres entrés, puis sortis, du match rejoint.</summary>
        event Action<IReadOnlyList<string>, IReadOnlyList<string>> PresenceChanged;

        /// <summary>Connexion perdue ou fermée.</summary>
        event Action Closed;

        /// <summary>Ouvre la connexion si elle ne l'est pas.</summary>
        Task ConnectAsync(CancellationToken cancellationToken);

        Task<MatchSocketJoin> JoinMatchAsync(string matchId, CancellationToken cancellationToken);

        Task LeaveMatchAsync(string matchId, CancellationToken cancellationToken);

        /// <summary>Envoie sans attendre. Une erreur d'envoi se traduit par <see cref="Closed"/>.</summary>
        void Send(string matchId, long opCode, byte[] payload);
    }
}
