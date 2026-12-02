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

        /// <summary>Enregistre l'export (<c>rpc_export_data</c>) dans un fichier de l'appareil ;
        /// rend son emplacement, à afficher.</summary>
        Task<(AccountOutcome Outcome, string Location)> ExportAsync(CancellationToken cancellationToken);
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
                (AccountOutcome outcome, string location) = await _service.ExportAsync(cancellationToken).ConfigureAwait(true);
                ExportLocation = outcome == AccountOutcome.Done ? location : ExportLocation;
                return KeyOf(outcome, TextKey.AccountExported);
            });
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
