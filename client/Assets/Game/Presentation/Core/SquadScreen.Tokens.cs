using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <content>Jeton d'entrée de l'hôte : à usage unique et valable 2 minutes (ADR 0011, point 2). Un
    /// siège de plus a consommé le jeton affiché ; un nouveau est demandé, comme avant l'expiration.</content>
    public sealed partial class SquadScreen
    {
        /// <summary>Le jeton est renouvelé quand il lui reste moins que cette marge (délai réseau compris).</summary>
        public const double TokenRefreshMarginSeconds = 10;

        /// <summary>Délai avant un nouvel essai quand le renouvellement du jeton a échoué.</summary>
        public const double TokenRetrySeconds = 2;

        private int _occupied;
        private bool _refreshing;
        private DateTimeOffset _tokenExpiresAt;
        private DateTimeOffset _retryAt;

        partial void RenewToken(bool connected, DateTimeOffset utcNow)
        {
            bool expiring = _tokenExpiresAt != default && utcNow >= _tokenExpiresAt.AddSeconds(-TokenRefreshMarginSeconds);
            if (QrToken.Length > 0 && _tokenExpiresAt != default && utcNow >= _tokenExpiresAt)
            {
                QrToken = string.Empty; // un code expiré ne fait plus entrer personne : il n'est plus affiché
            }

            // Le délai entre deux essais vaut pour les deux cas : plus de jeton, ou jeton bientôt expiré.
            bool due = (QrToken.Length == 0 || expiring) && utcNow >= _retryAt;
            if (Phase == SquadPhase.Hosting && connected && due && !_refreshing)
            {
                _retryAt = utcNow.AddSeconds(TokenRetrySeconds);
                _ = RefreshTokenAsync(_attempt, CancellationToken.None);
            }
        }

        partial void OnSeatsChanged(int occupied)
        {
            bool grew = occupied > _occupied;
            _occupied = occupied;
            if (grew && Phase == SquadPhase.Hosting && occupied > 1)
            {
                // Le jeton affiché a servi ; le suivant est demandé au prochain Update. L'entrant s'aligne
                // sur le code de resynchronisation, le seul qu'il sache régénérer (ADR 0011, points 1 et 6) :
                // il est affiché jusqu'à ce que l'hôte demande le code du joueur suivant.
                (QrToken, _retryAt, ShowsResyncCode) = (string.Empty, DateTimeOffset.MinValue, true);
            }
        }

        partial void TokenReceived(SquadTicket ticket) => _tokenExpiresAt = ticket.JoinTokenExpiresAt;

        /// <summary>Tout membre d'un match ouvert obtient un nouveau jeton du même match (ADR 0008, point 8) ;
        /// la cellule suit la même règle qu'à la création.</summary>
        private async Task RefreshTokenAsync(int attempt, CancellationToken cancellationToken)
        {
            if (_refreshing)
            {
                return;
            }

            _refreshing = true;
            BackendResult<SquadTicket> ticket = await Call(() => _backend.CreateSquadAsync(Cell() ?? string.Empty, cancellationToken)).ConfigureAwait(true);
            _refreshing = false;
            if (attempt == _attempt && Phase == SquadPhase.Hosting && ticket.IsSuccess && ticket.Value.MatchId == MatchId)
            {
                (QrToken, _tokenExpiresAt) = (ticket.Value.JoinToken, ticket.Value.JoinTokenExpiresAt);
            }
        }
    }
}
