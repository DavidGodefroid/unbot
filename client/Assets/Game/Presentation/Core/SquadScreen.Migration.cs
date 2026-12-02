using System;

namespace Game.Presentation
{
    /// <content>
    /// L'hôte désigné par le serveur (<c>SquadRoster</c>), suivi à chaque liste des sièges (ADR 0015,
    /// point 3). Un membre aligné promu après une migration affiche les codes : son repère est déjà
    /// celui de l'escouade, et son jeton vient de <c>rpc_create_squad</c> (ADR 0008, point 8), demandé au
    /// prochain <see cref="Update"/>. L'hôte d'origine revenu sans être l'hôte n'affiche plus de code ;
    /// son repère reste celui de l'escouade, il est donc aligné. Tant que l'hôte est inconnu (reprise
    /// après une coupure), rien ne change. Un membre promu avant d'être aligné n'affiche aucun code et
    /// reçoit la consigne de quitter l'escouade (<see cref="TextKey.SquadHostUnaligned"/>).
    /// </content>
    public sealed partial class SquadScreen
    {
        /// <summary>Vrai : ce téléphone devient l'hôte et doit afficher les codes ; faux : il cesse de
        /// l'être. <c>Game.App</c> démarre ou arrête alors l'affichage du code et la colocalisation de l'hôte.</summary>
        public event Action<bool> HostRoleChanged;

        /// <summary>Lien de resynchronisation de ce match reçu (appareil photo du système, ou saisi) :
        /// l'invité se réaligne ; l'hôte, qui est la référence, ne change pas son code.</summary>
        public void ResyncFromLink()
        {
            if (Phase == SquadPhase.Hosting)
            {
                MessageKey = TextKey.SquadHostResyncLink;
                return;
            }

            RestartAlignment();
        }

        private void FollowHost()
        {
            bool localHost = false;
            bool otherHost = false;
            for (int i = 0; i < _seats.Count; i++)
            {
                localHost |= _seats[i].IsHost && _seats[i].IsLocal;
                otherHost |= _seats[i].IsHost && !_seats[i].IsLocal;
            }

            if (localHost && Phase == SquadPhase.Aligned)
            {
                // Promu : aucun jeton encore ; le renouvellement le demande tout de suite.
                (Phase, QrToken, ShowsResyncCode, _tokenExpiresAt, _retryAt) = (SquadPhase.Hosting, string.Empty, false, default, DateTimeOffset.MinValue);
                HostRoleChanged?.Invoke(true);
            }
            else if (otherHost && Phase == SquadPhase.Hosting)
            {
                (Phase, AlignStep, QrToken, ShowsResyncCode, AskToHoldStill) = (SquadPhase.Aligned, SquadAlignStep.Aligned, string.Empty, false, false);
                HostRoleChanged?.Invoke(false);
            }

            // Promu avant d'être aligné : aucun code ne vaut sans repère d'escouade, et personne ne peut
            // plus lui en montrer (seul l'hôte en affiche). Il ne simule rien (SquadSession) ; quitter
            // l'escouade fait désigner un autre hôte par le serveur, puis il revient avec son code.
            if (localHost && Phase == SquadPhase.Aligning)
            {
                MessageKey = TextKey.SquadHostUnaligned;
            }
            else if (MessageKey == TextKey.SquadHostUnaligned)
            {
                MessageKey = string.Empty;
            }
        }
    }
}
