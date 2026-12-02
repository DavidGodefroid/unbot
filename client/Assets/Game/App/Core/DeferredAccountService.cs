using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Compte accessible depuis les réglages avant toute session (ADR 0009 point 2). Aucune connexion
    /// n'est établie pour afficher l'écran : elle l'est à la première opération qui en demande une
    /// (lier, exporter, supprimer), et seulement si l'avertissement de sécurité est accepté ; sinon
    /// l'opération rend <see cref="AccountOutcome.ConsentRequired"/> sans rien contacter.
    /// </summary>
    public sealed class DeferredAccountService : IAccountService
    {
        private readonly Func<bool> _warningAccepted;
        private readonly Func<IAccountService> _connect;
        private IAccountService _service;

        /// <param name="warningAccepted">L'avertissement de cette version est accepté.</param>
        /// <param name="connect">Crée le service connecté (transport du serveur) ; appelée une fois, au besoin.</param>
        public DeferredAccountService(Func<bool> warningAccepted, Func<IAccountService> connect)
        {
            _warningAccepted = warningAccepted ?? throw new ArgumentNullException(nameof(warningAccepted));
            _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        }

        /// <summary>Le service connecté a été créé.</summary>
        public bool Connected => _service != null;

        public Task<AccountOutcome> LinkAsync(AccountProvider provider, CancellationToken cancellationToken)
        {
            return _warningAccepted() ? Service().LinkAsync(provider, cancellationToken) : Task.FromResult(AccountOutcome.ConsentRequired);
        }

        public Task<AccountOutcome> DeleteAsync(CancellationToken cancellationToken)
        {
            return _warningAccepted() ? Service().DeleteAsync(cancellationToken) : Task.FromResult(AccountOutcome.ConsentRequired);
        }

        public Task<(AccountOutcome Outcome, string Location, string Content)> ExportAsync(CancellationToken cancellationToken)
        {
            return _warningAccepted() ? Service().ExportAsync(cancellationToken) : Task.FromResult((AccountOutcome.ConsentRequired, (string)null, (string)null));
        }

        private IAccountService Service()
        {
            return _service ??= _connect() ?? throw new InvalidOperationException(nameof(_connect));
        }
    }
}
