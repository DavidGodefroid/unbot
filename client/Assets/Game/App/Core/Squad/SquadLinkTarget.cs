using System;
using System.Threading;
using Game.Presentation;

namespace Game.App
{
    /// <summary>L'écran Escouade comme cible des liens profonds, et les messages des liens refusés.</summary>
    public sealed class SquadLinkTarget : ISquadLinkTarget
    {
        private readonly SquadScreen _screen;

        public SquadLinkTarget(SquadScreen screen)
        {
            _screen = screen ?? throw new ArgumentNullException(nameof(screen));
        }

        public string CurrentMatchId => _screen.MatchId;

        public bool IsConnectedMember => _screen.InSquad && _screen.Connected;

        public void JoinWithToken(string matchId, string joinToken) => _ = _screen.JoinAsync(matchId, joinToken, CancellationToken.None);

        /// <summary>Lien de resynchronisation : l'invité se réaligne, l'hôte garde son code.</summary>
        public void Resync() => _screen.ResyncFromLink();

        /// <summary>Lien reçu (système ou saisi) : décodé par le routeur ; un lien d'Unbot illisible laisse
        /// son message. Rend vrai si l'écran Escouade doit s'ouvrir.</summary>
        public bool Offer(SquadLinkRouter router, string url)
        {
            SquadLinkStatus status = (router ?? throw new ArgumentNullException(nameof(router))).Offer(url);
            return status == SquadLinkStatus.Valid ? router.HasPending
                : status != SquadLinkStatus.Foreign && Show(SquadLinkOutcome.Invalid, status);
        }

        /// <summary>Après <see cref="SquadLinkRouter.Update"/> : un lien refusé laisse son message à l'écran.
        /// Rend vrai si l'écran Escouade doit s'ouvrir (lien traité ou refusé).</summary>
        public bool Show(SquadLinkOutcome outcome, SquadLinkStatus status)
        {
            switch (outcome)
            {
                case SquadLinkOutcome.Invalid:
                    _screen.ShowMessage(SquadScreen.LinkMessageKey(status == SquadLinkStatus.UnsupportedVersion, false));
                    return true;
                case SquadLinkOutcome.ResyncRefused:
                    _screen.ShowMessage(SquadScreen.LinkMessageKey(false, true));
                    return true;
                case SquadLinkOutcome.ResyncWhileReconnecting:
                    _screen.ShowMessage(SquadScreen.LinkMessageKey(false, true, true));
                    return true;
                case SquadLinkOutcome.JoinRequested:
                case SquadLinkOutcome.Resynced:
                case SquadLinkOutcome.AlreadyMember:
                    return true;
                default:
                    return false;
            }
        }
    }
}
