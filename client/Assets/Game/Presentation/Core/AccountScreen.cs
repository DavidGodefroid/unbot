using System;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Presentation
{
    /// <summary>Fournisseur de compte pour la liaison (section 6, « Comptes »).</summary>
    public enum AccountProvider
    {
        Apple = 0,
        Google = 1,
    }

    /// <summary>Issue d'une opération sur le compte.</summary>
    public enum AccountOutcome
    {
        Done = 0,

        /// <summary>Serveur injoignable ou mode hors connexion.</summary>
        Offline = 1,

        /// <summary>Pas encore possible dans cette version (connexion Apple ou Google non intégrée).</summary>
        Unavailable = 2,

        /// <summary>Le compte Apple ou Google est déjà lié à un autre joueur.</summary>
        AlreadyLinked = 3,
        Failed = 4,
        Cancelled = 5,

        /// <summary>Avertissement de sécurité pas encore accepté : aucune connexion avant (ADR 0009).</summary>
        ConsentRequired = 6,
    }

    /// <summary>Opérations sur le compte, faites par <c>Game.App</c> avec le transport Nakama.</summary>
    public interface IAccountService
    {
        Task<AccountOutcome> LinkAsync(AccountProvider provider, CancellationToken cancellationToken);

        /// <summary>Irréversible : n'est appelée qu'après la confirmation explicite du joueur.</summary>
        Task<AccountOutcome> DeleteAsync(CancellationToken cancellationToken);

        /// <summary>Export (<c>rpc_export_data</c>) : enregistré dans un fichier de l'appareil ; rend son
        /// emplacement et son contenu, affiché à l'écran et copiable (le dossier privé de l'application
        /// n'est pas accessible au joueur ; pas de feuille de partage sans code natif).</summary>
        Task<(AccountOutcome Outcome, string Location, string Content)> ExportAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// Écran Compte (annexe C, Réglages ; section 7 : suppression et export depuis les réglages) :
    /// lier à Apple ou Google, exporter ses données, supprimer le compte. La suppression exige deux
    /// gestes : <see cref="ArmDeletion"/> (écran de confirmation), puis <see cref="ConfirmDeletionAsync"/>.
    /// Une seule opération à la fois.
    /// </summary>
    public sealed class AccountScreen
    {
        private readonly IAccountService _service;
        private bool _armed;

        public AccountScreen(IAccountService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        public bool IsBusy { get; private set; }

        /// <summary>Message de la dernière opération, <c>null</c> avant la première.</summary>
        public string MessageKey { get; private set; }

        /// <summary>Emplacement du dernier export réussi, argument de <see cref="TextKey.AccountExported"/>.</summary>
        public string ExportLocation { get; private set; }

        /// <summary>Contenu du dernier export réussi (JSON), affiché à l'écran ; <c>null</c> avant.</summary>
        public string ExportContent { get; private set; }

        /// <summary>Le compte est supprimé : plus aucune opération ; l'application attend que le
        /// joueur choisisse de recommencer (<see cref="TextKey.AccountRestart"/>).</summary>
        public bool IsDeleted { get; private set; }

        /// <summary>Le compte vient d'être supprimé : arrêter la session et le backend.</summary>
        public event Action Deleted;

        /// <summary>Clé du message d'une issue ; <paramref name="done"/> pour une réussite.</summary>
        public static string KeyOf(AccountOutcome outcome, string done)
        {
            switch (outcome)
            {
                case AccountOutcome.Done: return done;
                case AccountOutcome.Offline: return TextKey.AccountOffline;
                case AccountOutcome.Unavailable: return TextKey.AccountUnavailable;
                case AccountOutcome.AlreadyLinked: return TextKey.AccountAlreadyLinked;
                case AccountOutcome.ConsentRequired: return TextKey.AccountConsentRequired;
                case AccountOutcome.Cancelled: return null;
                default: return TextKey.AccountFailed;
            }
        }

        public Task LinkAsync(AccountProvider provider, CancellationToken cancellationToken)
        {
            return Run(async () => KeyOf(await _service.LinkAsync(provider, cancellationToken).ConfigureAwait(true), TextKey.AccountLinked));
        }

        public Task ExportAsync(CancellationToken cancellationToken)
        {
            return Run(async () =>
            {
                (AccountOutcome outcome, string location, string content) = await _service.ExportAsync(cancellationToken).ConfigureAwait(true);
                if (outcome == AccountOutcome.Done)
                {
                    (ExportLocation, ExportContent) = (location, content);
                }

                return KeyOf(outcome, TextKey.AccountExported);
            });
        }

        /// <summary>Copie le dernier export dans le presse-papiers du système.</summary>
        /// <param name="clipboard">Écrit dans le presse-papiers (<c>GUIUtility.systemCopyBuffer</c> dans Unity).</param>
        public void CopyExport(Action<string> clipboard)
        {
            _ = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
            if (ExportContent != null && !IsBusy)
            {
                clipboard(ExportContent);
                MessageKey = TextKey.AccountCopied;
            }
        }

        /// <summary>Premier geste : l'écran de confirmation s'ouvre.</summary>
        public void ArmDeletion() => _armed = true;

        /// <summary>Le joueur renonce sur l'écran de confirmation.</summary>
        public void DisarmDeletion() => _armed = false;

        /// <summary>Second geste ; sans <see cref="ArmDeletion"/> préalable, rien n'est supprimé.</summary>
        public Task ConfirmDeletionAsync(CancellationToken cancellationToken)
        {
            if (!_armed || IsBusy)
            {
                return Task.CompletedTask;
            }

            _armed = false;
            return Run(async () =>
            {
                AccountOutcome outcome = await _service.DeleteAsync(cancellationToken).ConfigureAwait(true);
                if (outcome == AccountOutcome.Done)
                {
                    IsDeleted = true;
                    Deleted?.Invoke();
                }

                return KeyOf(outcome, TextKey.AccountDeleted);
            });
        }

        private async Task Run(Func<Task<string>> operation)
        {
            if (IsBusy || IsDeleted)
            {
                return;
            }

            IsBusy = true;
            try
            {
                MessageKey = await operation().ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                MessageKey = TextKey.AccountFailed;
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
