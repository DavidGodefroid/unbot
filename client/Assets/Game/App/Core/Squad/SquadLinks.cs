using System;

namespace Game.App
{
    /// <summary>Usage d'un lien d'escouade (ADR 0011, points 2 et 6).</summary>
    public enum SquadLinkKind
    {
        /// <summary><c>unbot://squad/1/&lt;match&gt;/&lt;jeton&gt;</c> : entrée d'un nouveau joueur, par <c>rpc_join_squad</c>.</summary>
        Join = 0,

        /// <summary><c>unbot://squad/1/&lt;match&gt;/resync</c> : un membre connecté refait la colocalisation, sans RPC.</summary>
        Resync = 1,
    }

    /// <summary>Verdict du décodage d'un lien, comme <c>Game.AR.Coloc.QrPayloadStatus</c>.</summary>
    public enum SquadLinkStatus
    {
        Valid = 0,

        /// <summary>Pas un lien d'Unbot : ignoré sans message.</summary>
        Foreign = 1,

        /// <summary>Lien d'une version que ce client ne lit pas : proposer la mise à jour.</summary>
        UnsupportedVersion = 2,

        /// <summary>Lien d'Unbot mal formé (saisie fautive, lien tronqué).</summary>
        Malformed = 3,
    }

    /// <summary>Lien d'escouade décodé.</summary>
    public readonly struct SquadLink
    {
        public SquadLink(SquadLinkKind kind, string matchId, string joinToken)
        {
            Kind = kind;
            MatchId = matchId ?? string.Empty;
            JoinToken = kind == SquadLinkKind.Join ? joinToken ?? string.Empty : string.Empty;
        }

        public SquadLinkKind Kind { get; }

        public string MatchId { get; }

        /// <summary>Jeton à usage unique ; vide pour une resynchronisation.</summary>
        public string JoinToken { get; }
    }

    /// <summary>Décodage d'un lien. <c>Game.App</c> l'implémente par <c>QrPayload.TryDecode</c>
    /// (<c>QrPayloadLinkDecoder</c>), le seul code qui connaisse le format.</summary>
    public interface ISquadLinkDecoder
    {
        SquadLinkStatus TryDecode(string url, out SquadLink link);
    }

    /// <summary>Ce que l'application fait d'un lien : l'écran Escouade.</summary>
    public interface ISquadLinkTarget
    {
        /// <summary>Match en cours, vide hors escouade.</summary>
        string CurrentMatchId { get; }

        /// <summary>Vrai si le joueur local est connecté à <see cref="CurrentMatchId"/>.</summary>
        bool IsConnectedMember { get; }

        /// <summary>Appelle <c>rpc_join_squad</c> avec le jeton, puis entre dans le match.</summary>
        void JoinWithToken(string matchId, string joinToken);

        /// <summary>Relance la colocalisation (section 5, étape 7), sans RPC.</summary>
        void Resync();
    }

    /// <summary>Ce qu'est devenu le dernier lien.</summary>
    public enum SquadLinkOutcome
    {
        None = 0,

        /// <summary>Gardé en attendant le consentement (ADR 0009) ou l'écran Escouade.</summary>
        Pending = 1,

        /// <summary>Entrée demandée à l'écran Escouade.</summary>
        JoinRequested = 2,

        /// <summary>Resynchronisation demandée.</summary>
        Resynced = 3,

        /// <summary>Lien mal formé ou d'une autre version.</summary>
        Invalid = 4,

        /// <summary>Resynchronisation d'un match dont le joueur n'est pas un membre connecté : ignorée.</summary>
        ResyncRefused = 5,

        /// <summary>Lien d'entrée du match où le joueur est déjà : rien n'est appelé, le jeton reste libre.</summary>
        AlreadyMember = 6,

        /// <summary>Resynchronisation du match en cours pendant une reprise de connexion : à refaire après.</summary>
        ResyncWhileReconnecting = 7,

        /// <summary>Pas d'escouade possible (hors connexion, mode test) : le lien est abandonné.</summary>
        Unavailable = 8,
    }

    /// <summary>
    /// Liens profonds <c>unbot://squad/1/…</c> (ADR 0011) : ceux du lancement
    /// (<c>Application.absoluteURL</c>), ceux reçus en cours de route (<c>Application.deepLinkActivated</c>)
    /// et ceux saisis à la main (repli quand l'appareil photo ne lit pas les QR). Un lien est décodé à
    /// l'arrivée, sans réseau, puis gardé jusqu'à ce que l'avertissement et les permissions soient passés
    /// (ADR 0009 : aucun appel réseau avant) et que l'écran Escouade soit prêt ; seul le plus récent
    /// compte. Une resynchronisation n'appelle jamais <c>rpc_join_squad</c> et n'est acceptée que d'un
    /// membre connecté de ce match. Un seul thread : celui du jeu.
    /// </summary>
    public sealed class SquadLinkRouter
    {
        private readonly ISquadLinkDecoder _decoder;
        private SquadLink? _pending;
        private string _pendingUrl;

        public SquadLinkRouter(ISquadLinkDecoder decoder)
        {
            _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
        }

        public bool HasPending => _pending.HasValue;

        /// <summary>Sort du dernier lien offert ou traité.</summary>
        public SquadLinkOutcome LastOutcome { get; private set; }

        /// <summary>Verdict du dernier décodage, pour le message de l'écran Escouade.</summary>
        public SquadLinkStatus LastStatus { get; private set; }

        /// <summary>Un lien reçu. Rend le verdict du décodage ; un lien étranger ne change rien.</summary>
        public SquadLinkStatus Offer(string url)
        {
            string text = url?.Trim();
            if (string.IsNullOrEmpty(text) || (_pending.HasValue && text == _pendingUrl))
            {
                return SquadLinkStatus.Valid;
            }

            SquadLinkStatus status = _decoder.TryDecode(text, out SquadLink link);
            if (status == SquadLinkStatus.Foreign)
            {
                return status;
            }

            LastStatus = status;
            if (status != SquadLinkStatus.Valid)
            {
                LastOutcome = SquadLinkOutcome.Invalid;
                return status;
            }

            (_pending, _pendingUrl, LastOutcome) = (link, text, SquadLinkOutcome.Pending);
            return status;
        }

        /// <summary>À chaque image : traite le lien en attente si le joueur a consenti et que
        /// <paramref name="target"/> existe.</summary>
        /// <param name="consented">Avertissement accepté et permissions répondues (<c>AppFlow.Consent</c>).</param>
        /// <param name="target">L'écran Escouade, ou <c>null</c> tant qu'il ne peut rien faire (pas de backend).</param>
        public SquadLinkOutcome Update(bool consented, ISquadLinkTarget target) => Update(consented, target, true);

        /// <param name="consented">Avertissement accepté et permissions répondues.</param>
        /// <param name="target">L'écran Escouade, ou <c>null</c> tant qu'il n'existe pas encore.</param>
        /// <param name="squadAvailable">Faux si aucune escouade n'est possible dans cette session (hors
        /// connexion, mode test) : après le consentement, le lien est abandonné avec <see cref="SquadLinkOutcome.Unavailable"/>.</param>
        public SquadLinkOutcome Update(bool consented, ISquadLinkTarget target, bool squadAvailable)
        {
            if (!_pending.HasValue)
            {
                return SquadLinkOutcome.None;
            }

            if (consented && !squadAvailable)
            {
                (_pending, _pendingUrl) = (null, null);
                return LastOutcome = SquadLinkOutcome.Unavailable;
            }

            if (!consented || target == null)
            {
                return SquadLinkOutcome.Pending;
            }

            SquadLink link = _pending.Value;
            (_pending, _pendingUrl) = (null, null);
            bool member = target.IsConnectedMember && string.Equals(target.CurrentMatchId, link.MatchId, StringComparison.Ordinal);
            if (link.Kind == SquadLinkKind.Resync)
            {
                if (!member)
                {
                    bool thisMatch = target.CurrentMatchId.Length > 0 && string.Equals(target.CurrentMatchId, link.MatchId, StringComparison.Ordinal);
                    return LastOutcome = thisMatch ? SquadLinkOutcome.ResyncWhileReconnecting : SquadLinkOutcome.ResyncRefused;
                }

                target.Resync();
                return LastOutcome = SquadLinkOutcome.Resynced;
            }

            if (member)
            {
                return LastOutcome = SquadLinkOutcome.AlreadyMember;
            }

            target.JoinWithToken(link.MatchId, link.JoinToken);
            return LastOutcome = SquadLinkOutcome.JoinRequested;
        }
    }
}
