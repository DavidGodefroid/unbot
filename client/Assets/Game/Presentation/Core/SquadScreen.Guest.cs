using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>Étape de la colocalisation, miroir de <c>Game.AR.Coloc.ColocalizationStep</c>.</summary>
    public enum SquadAlignStep
    {
        Idle = 0,
        WaitingForCode = 1,
        WaitingForStillHost = 2,
        Observing = 3,
        Aligned = 4,
        TimedOut = 5,
    }

    /// <content>L'invité : entrée par un lien (appareil photo du système, ou lien saisi en repli,
    /// ADR 0011), puis colocalisation guidée et resynchronisation (section 5, étapes 4 à 7).</content>
    public sealed partial class SquadScreen
    {
        /// <summary>L'invité vient d'entrer, ou demande à se réaligner : <c>Game.App</c> (re)démarre
        /// <c>ColocalizationSession</c>.</summary>
        public event Action AlignmentRequested;

        /// <summary>Lien saisi à la main, pour <c>SquadLinkRouter</c>.</summary>
        public event Action<string> LinkEntered;

        public SquadAlignStep AlignStep { get; private set; }

        /// <summary>Champ de saisie du lien ouvert (repli quand l'appareil photo ne lit pas les QR).</summary>
        public bool EnteringLink { get; private set; }

        /// <summary>Texte de l'étape de l'invité.</summary>
        public string AlignKey => AlignStep switch
        {
            SquadAlignStep.WaitingForCode => TextKey.SquadAlignAim,
            SquadAlignStep.WaitingForStillHost => TextKey.SquadAlignHostMoving,
            SquadAlignStep.Observing => TextKey.SquadAlignObserving,
            SquadAlignStep.Aligned => TextKey.SquadAlignDone,
            SquadAlignStep.TimedOut => TextKey.SquadAlignFailed,
            _ => string.Empty,
        };

        /// <summary>Message d'un lien refusé par le routeur : mal formé, d'une autre version,
        /// resynchronisation d'une autre escouade, ou de celle-ci pendant une reprise de connexion.</summary>
        public static string LinkMessageKey(bool outdated, bool resyncRefused, bool reconnecting = false) =>
            reconnecting ? TextKey.SquadResyncReconnecting
            : resyncRefused ? TextKey.SquadResyncRefused : outdated ? TextKey.SquadLinkOutdated : TextKey.SquadLinkInvalid;

        /// <summary>Lien d'entrée décodé (<c>SquadLinkRouter</c>) : <c>rpc_join_squad</c>, puis le match.</summary>
        public Task JoinAsync(string matchId, string joinToken, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(joinToken))
            {
                return Task.CompletedTask;
            }

            if (Phase != SquadPhase.Idle)
            {
                // Un lien qui ne peut pas servir maintenant le dit, au lieu d'être ignoré.
                MessageKey = Phase == SquadPhase.Creating || Phase == SquadPhase.Joining ? TextKey.SquadEntryInProgress : TextKey.SquadLeaveFirst;
                return Task.CompletedTask;
            }

            return JoinCoreAsync(matchId ?? string.Empty, joinToken, ++_attempt, cancellationToken);
        }

        /// <summary>Étape de <c>ColocalizationSession</c>, à chaque image.</summary>
        public void SetAlignStep(SquadAlignStep step)
        {
            if (Phase == SquadPhase.Aligning || Phase == SquadPhase.Aligned)
            {
                AlignStep = step;
                Phase = step == SquadAlignStep.Aligned ? SquadPhase.Aligned : SquadPhase.Aligning;
            }
        }

        public void OpenLinkEntry() => (EnteringLink, MessageKey) = (Phase == SquadPhase.Idle, string.Empty);

        public void CloseLinkEntry() => EnteringLink = false;

        public void SubmitLink(string text)
        {
            if (EnteringLink && !string.IsNullOrWhiteSpace(text))
            {
                EnteringLink = false;
                LinkEntered?.Invoke(text.Trim());
            }
        }

        /// <summary>Message du routeur de liens.</summary>
        public void ShowMessage(string textKey) => MessageKey = textKey ?? string.Empty;

        private void RestartAlignment()
        {
            if (Phase == SquadPhase.Aligning || Phase == SquadPhase.Aligned)
            {
                (Phase, AlignStep) = (SquadPhase.Aligning, SquadAlignStep.WaitingForCode);
                AlignmentRequested?.Invoke();
            }
        }

        private async Task JoinCoreAsync(string matchId, string token, int attempt, CancellationToken cancellationToken)
        {
            (Phase, MessageKey, EnteringLink) = (SquadPhase.Joining, string.Empty, false);
            BackendResult<SquadTicket> ticket = await Call(() => _backend.JoinSquadAsync(token, cancellationToken)).ConfigureAwait(true);
            if (attempt != _attempt)
            {
                return;
            }

            if (!ticket.IsSuccess)
            {
                Reset(ticket.Error switch
                {
                    BackendErrorCode.SquadFull => TextKey.SquadFull,
                    BackendErrorCode.Expired or BackendErrorCode.NotFound => TextKey.SquadTokenSpent,
                    _ => ErrorKey(ticket.Error),
                });
                return;
            }

            string id = string.IsNullOrEmpty(ticket.Value.MatchId) ? matchId : ticket.Value.MatchId;
            if (await Enter(id, false, attempt, cancellationToken).ConfigureAwait(true))
            {
                (Phase, AlignStep) = (SquadPhase.Aligning, SquadAlignStep.WaitingForCode);
                AlignmentRequested?.Invoke();
            }
        }
    }
}
