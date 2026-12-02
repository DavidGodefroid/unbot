using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>Étape de l'écran Escouade.</summary>
    public enum SquadPhase
    {
        /// <summary>Hors escouade : créer, ou rejoindre (appareil photo du système, ou lien saisi).</summary>
        Idle = 0,

        /// <summary><c>rpc_create_squad</c> puis entrée dans le match.</summary>
        Creating = 1,

        /// <summary><c>rpc_join_squad</c> puis entrée dans le match.</summary>
        Joining = 2,

        /// <summary>Hôte : QR affiché, membres.</summary>
        Hosting = 3,

        /// <summary>Invité : colocalisation (section 5, étapes 4 à 6).</summary>
        Aligning = 4,

        /// <summary>Invité aligné : membres, resynchroniser, quitter.</summary>
        Aligned = 5,
    }

    /// <summary>Un siège de l'escouade, d'après <c>SquadRoster</c>.</summary>
    public readonly struct SquadSeatRow
    {
        public SquadSeatRow(uint seat, bool isLocal, bool isHost, bool connected, string displayName = null)
        {
            Seat = seat;
            IsLocal = isLocal;
            IsHost = isHost;
            Connected = connected;
            _displayName = displayName;
        }

        private readonly string _displayName;

        /// <summary>Pseudonyme filtré par le serveur (<c>SeatAssignment.display_name</c>, ADR 0015) ; vide sans pseudonyme.</summary>
        public string DisplayName => _displayName ?? string.Empty;

        public uint Seat { get; }

        public bool IsLocal { get; }

        public bool IsHost { get; }

        public bool Connected { get; }
    }

    /// <summary>Entrée et sortie du match d'escouade, par le transport (<c>Game.App</c>).</summary>
    public interface ISquadMatchEntry
    {
        /// <summary>Entre dans le match ; faux si le serveur refuse ou que la connexion échoue.</summary>
        Task<bool> EnterAsync(string matchId, bool creator, CancellationToken cancellationToken);

        Task LeaveAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// Écran Escouade (annexe C ; section 5, « Colocalisation par QR code » ; ADR 0011) : créer une
    /// escouade et afficher son QR, un nouveau jeton à chaque entrée (usage unique) et avant expiration,
    /// resynchroniser, quitter. Les appels passent par <see cref="IBackend"/> et <see cref="ISquadMatchEntry"/> ; une réponse arrivée après un geste plus récent est ignorée.
    /// Le QR lui-même (motif, taille physique) est dessiné par <c>Game.App</c> à partir de
    /// <see cref="QrMatchId"/> et <see cref="QrToken"/>.
    /// </summary>
    public sealed partial class SquadScreen
    {
        private readonly IBackend _backend;
        private readonly ISquadMatchEntry _entry;
        private readonly List<SquadSeatRow> _seats = new List<SquadSeatRow>();
        private int _attempt;

        public SquadScreen(IBackend backend, ISquadMatchEntry entry)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        }

        /// <summary>L'hôte vient d'entrer : <c>Game.App</c> démarre l'affichage du code.</summary>
        public event Action HostingStarted;

        /// <summary>Hors escouade, de nouveau : <c>Game.App</c> rend la main au solo.</summary>
        public event Action Left;

        public SquadPhase Phase { get; private set; }

        public string MatchId { get; private set; } = string.Empty;

        /// <summary>Jeton du QR de l'hôte ; vide pour le QR de resynchronisation.</summary>
        public string QrToken { get; private set; } = string.Empty;

        /// <summary>Match du QR ; vide si aucun QR n'est à afficher.</summary>
        public string QrMatchId => Phase == SquadPhase.Hosting && (ShowsResyncCode || QrToken.Length > 0) ? MatchId : string.Empty;

        /// <summary>L'hôte affiche le QR de resynchronisation au lieu de celui d'entrée : après chaque
        /// entrée (l'entrant s'aligne dessus) et sur « resynchroniser ».</summary>
        public bool ShowsResyncCode { get; private set; }

        /// <summary>Bouton de l'hôte qui bascule entre les deux codes.</summary>
        public string HostCodeButtonKey => ShowsResyncCode ? TextKey.SquadNextPlayerCode : TextKey.SquadResync;

        /// <summary>Change quand l'affichage de l'écran doit être refait.</summary>
        public int Version
        {
            get
            {
                int hash = ((int)Phase * 31) + (Connected ? 1 : 0) + (ShowsResyncCode ? 2 : 0) + (AskToHoldStill ? 4 : 0) + (EnteringLink ? 8 : 0);
                hash = (hash * 31) + StatusKey.GetHashCode() + (MessageKey.GetHashCode() * 7) + QrToken.GetHashCode();
                for (int i = 0; i < _seats.Count; i++)
                {
                    SquadSeatRow seat = _seats[i];
                    hash = (hash * 31) + (int)seat.Seat + (seat.Connected ? 16 : 0) + (seat.IsHost ? 32 : 0) + (seat.IsLocal ? 64 : 0);
                    hash = (hash * 31) + seat.DisplayName.GetHashCode();
                }

                return hash;
            }
        }

        /// <summary>« Ne bougez pas » : QR affiché et hôte en mouvement.</summary>
        public bool AskToHoldStill { get; private set; }

        /// <summary>Connexion au match établie (pas en reprise après une coupure).</summary>
        public bool Connected { get; private set; }

        /// <summary>Dernier message à afficher (<see cref="TextKey"/>), vide sans message.</summary>
        public string MessageKey { get; private set; } = string.Empty;

        public IReadOnlyList<SquadSeatRow> Seats => _seats;

        public bool InSquad => Phase == SquadPhase.Hosting || Phase == SquadPhase.Aligning || Phase == SquadPhase.Aligned;

        /// <summary>Consigne principale de l'écran, selon l'étape.</summary>
        public string StatusKey => InSquad && !Connected ? TextKey.SquadReconnecting : Phase switch
        {
            SquadPhase.Creating => TextKey.SquadCreating,
            SquadPhase.Hosting => AskToHoldStill ? TextKey.SquadHoldStill
                : ShowsResyncCode ? TextKey.SquadShowResyncCode
                : QrToken.Length == 0 ? TextKey.SquadNewCode
                : TextKey.SquadShowCode,
            SquadPhase.Joining => TextKey.SquadJoining,
            SquadPhase.Aligning or SquadPhase.Aligned => AlignKey,
            _ => TextKey.SquadJoinHint,
        };

        /// <summary>Cellule du joueur, même règle qu'en solo (vide sans localisation) : passée à chaque
        /// <c>rpc_create_squad</c>, renouvellement du jeton compris.</summary>
        public Func<string> Cell { get; set; } = () => string.Empty;

        /// <summary>« Joueur 2 », ou le pseudonyme ; « (vous) », « · hôte », « · déconnecté ».</summary>
        public static string SeatText(TextTable texts, SquadSeatRow seat)
        {
            _ = texts ?? throw new ArgumentNullException(nameof(texts));
            string text = seat.DisplayName.Length > 0 ? seat.DisplayName : texts.Format(TextKey.SquadSeat, TextTable.Number(seat.Seat));
            text = seat.IsLocal ? texts.Format(TextKey.SquadSeatYou, text) : text;
            text = seat.IsHost ? texts.Format(TextKey.SquadSeatHost, text) : text;
            return seat.Connected ? text : texts.Format(TextKey.SquadSeatAway, text);
        }

        public Task CreateAsync(string cell, CancellationToken cancellationToken)
        {
            if (Phase != SquadPhase.Idle)
            {
                return Task.CompletedTask;
            }

            return CreateCoreAsync(cell ?? string.Empty, ++_attempt, cancellationToken);
        }

        /// <summary>Bouton « resynchroniser » (section 5, étape 7) : l'hôte affiche le QR de
        /// resynchronisation, ou revient au QR d'entrée.</summary>
        public void Resync()
        {
            if (Phase == SquadPhase.Hosting)
            {
                ShowsResyncCode = !ShowsResyncCode;
            }
            else
            {
                RestartAlignment();
            }
        }

        public async Task LeaveAsync(CancellationToken cancellationToken)
        {
            if (Phase == SquadPhase.Idle)
            {
                return;
            }

            bool entered = InSquad;
            ++_attempt;
            Reset(string.Empty);
            if (entered)
            {
                await _entry.LeaveAsync(cancellationToken).ConfigureAwait(true);
            }

            Left?.Invoke();
        }

        /// <summary>Le transport a rendu la place (plus de 30 s sans connexion) : retour au solo.</summary>
        public void OnMatchEnded()
        {
            if (Phase == SquadPhase.Idle)
            {
                return;
            }

            ++_attempt;
            Reset(TextKey.SquadReturnedToSolo);
            Left?.Invoke();
        }

        /// <summary>À chaque image : état du transport et de la colocalisation, jeton à renouveler.</summary>
        public void Update(bool connected, bool askToHoldStill, DateTimeOffset utcNow)
        {
            Connected = InSquad && connected;
            AskToHoldStill = Phase == SquadPhase.Hosting && askToHoldStill;
            RenewToken(connected, utcNow);
        }

        /// <summary>Sièges du dernier <c>SquadRoster</c>.</summary>
        public void SetSeats(IReadOnlyList<SquadSeatRow> seats)
        {
            _ = seats ?? throw new ArgumentNullException(nameof(seats));
            _seats.Clear();
            _seats.AddRange(seats);
            FollowHost();
            OnSeatsChanged(seats.Count);
        }

        private async Task CreateCoreAsync(string cell, int attempt, CancellationToken cancellationToken)
        {
            (Phase, MessageKey, EnteringLink) = (SquadPhase.Creating, string.Empty, false);
            BackendResult<SquadTicket> ticket = await Call(() => _backend.CreateSquadAsync(cell, cancellationToken)).ConfigureAwait(true);
            if (attempt != _attempt)
            {
                return;
            }

            if (!ticket.IsSuccess)
            {
                Reset(ErrorKey(ticket.Error));
                return;
            }

            if (!await Enter(ticket.Value.MatchId, true, attempt, cancellationToken).ConfigureAwait(true))
            {
                return;
            }

            (Phase, QrToken) = (SquadPhase.Hosting, ticket.Value.JoinToken);
            TokenReceived(ticket.Value);
            HostingStarted?.Invoke();
        }

        private async Task<bool> Enter(string matchId, bool creator, int attempt, CancellationToken cancellationToken)
        {
            bool entered;
            try
            {
                entered = await _entry.EnterAsync(matchId, creator, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                entered = false;
            }

            if (attempt != _attempt)
            {
                if (entered)
                {
                    await _entry.LeaveAsync(CancellationToken.None).ConfigureAwait(true);
                }

                return false;
            }

            if (!entered)
            {
                Reset(TextKey.SquadEntryFailed);
                return false;
            }

            (MatchId, Connected) = (matchId, true);
            return true;
        }

        partial void RenewToken(bool connected, DateTimeOffset utcNow);

        partial void OnSeatsChanged(int occupied);

        partial void TokenReceived(SquadTicket ticket);

        private static async Task<BackendResult<SquadTicket>> Call(Func<Task<BackendResult<SquadTicket>>> call)
        {
            try
            {
                return await call().ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                return BackendResult<SquadTicket>.Failure(BackendErrorCode.Offline, exception.Message);
            }
        }

        private static string ErrorKey(BackendErrorCode error) => error switch
        {
            BackendErrorCode.InvalidArgument => TextKey.SquadLinkInvalid,
            _ => TextKey.SquadServerUnreachable,
        };

        private void Reset(string messageKey)
        {
            (Phase, MatchId, QrToken, ShowsResyncCode, AskToHoldStill) = (SquadPhase.Idle, string.Empty, string.Empty, false, false);
            (Connected, MessageKey) = (false, messageKey);
            OnSeatsChanged(0);
            (AlignStep, EnteringLink) = (SquadAlignStep.Idle, false);
            _seats.Clear();
        }
    }
}
