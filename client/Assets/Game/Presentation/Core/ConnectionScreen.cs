using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>État de l'écran Démarrage.</summary>
    public enum ConnectionState
    {
        Connecting = 0,

        /// <summary>Profil reçu : le jeu continue en ligne.</summary>
        Online = 1,

        /// <summary>Pas de serveur : proposer le mode hors connexion ou réessayer.</summary>
        OfflineOffer = 2,

        /// <summary>Version majeure de l'API différente : proposer la mise à jour, ou le hors connexion.</summary>
        UpdateRequired = 3,

        /// <summary>Le joueur a choisi de jouer hors connexion.</summary>
        OfflineChosen = 4,
    }

    /// <summary>
    /// Écran Démarrage (annexe C) : logo et connexion au serveur ; sans réseau après
    /// <see cref="PresentationSettings.OfflineOfferSeconds"/>, proposer le mode hors connexion.
    /// La connexion se juge sur <c>rpc_get_profile</c>, dont le profil sert ensuite à la session
    /// (expérience, meilleure série). Le flux de l'application ne lance cet écran qu'après
    /// l'avertissement et les permissions : aucun appel réseau avant.
    /// </summary>
    public sealed class ConnectionScreen
    {
        private readonly PresentationSettings _settings;
        private IBackend _backend;
        private float _elapsed;
        private int _attempt;

        public ConnectionScreen(PresentationSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public ConnectionState State { get; private set; }

        /// <summary>Profil reçu à l'état <see cref="ConnectionState.Online"/>, sinon <c>null</c>.</summary>
        public PlayerProfile Profile { get; private set; }

        /// <summary>La session peut démarrer : en ligne, ou hors connexion choisi.</summary>
        public bool IsResolved => State == ConnectionState.Online || State == ConnectionState.OfflineChosen;

        /// <summary>Message de l'écran ; le titre est <see cref="TextKey.AppName"/>.</summary>
        public string MessageKey => State == ConnectionState.OfflineOffer ? TextKey.BootServerUnreachable
            : State == ConnectionState.UpdateRequired ? TextKey.BootUpdateRequired
            : TextKey.BootConnecting;

        /// <summary>Bouton « Jouer hors connexion ».</summary>
        public bool ShowsChoices => State == ConnectionState.OfflineOffer || State == ConnectionState.UpdateRequired;

        /// <summary>Bouton « Réessayer » : serveur injoignable seulement ; réessayer n'y change rien
        /// quand la version est périmée.</summary>
        public bool ShowsRetry => State == ConnectionState.OfflineOffer;

        /// <summary>Bouton « Mettre à jour », vers la fiche du store (<see cref="StoreLinks"/>).</summary>
        public bool ShowsUpdate => State == ConnectionState.UpdateRequired;

        /// <summary>Lance (ou relance) la connexion.</summary>
        public Task StartAsync(IBackend backend, CancellationToken cancellationToken)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            return ConnectAsync(cancellationToken);
        }

        /// <summary>À chaque image : après le délai sans réponse, l'offre du mode hors connexion.</summary>
        public void Tick(float deltaSeconds)
        {
            if (State != ConnectionState.Connecting)
            {
                return;
            }

            _elapsed += MathF.Max(0f, deltaSeconds);
            if (_elapsed >= _settings.OfflineOfferSeconds)
            {
                State = ConnectionState.OfflineOffer;
            }
        }

        public void ChooseOffline()
        {
            if (ShowsChoices)
            {
                State = ConnectionState.OfflineChosen;
            }
        }

        public Task RetryAsync(CancellationToken cancellationToken)
        {
            return ShowsRetry && _backend != null ? ConnectAsync(cancellationToken) : Task.CompletedTask;
        }

        private async Task ConnectAsync(CancellationToken cancellationToken)
        {
            int attempt = ++_attempt;
            (State, Profile, _elapsed) = (ConnectionState.Connecting, null, 0f);
            BackendResult<PlayerProfile> result;
            try
            {
                result = await _backend.GetProfileAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                result = BackendResult<PlayerProfile>.Failure(BackendErrorCode.Offline, exception.Message);
            }

            // Une réponse arrivée après le choix du joueur, ou d'un essai remplacé, ne change rien.
            if (attempt != _attempt || State == ConnectionState.OfflineChosen)
            {
                return;
            }

            if (result.IsSuccess)
            {
                (State, Profile) = (ConnectionState.Online, result.Value);
            }
            else
            {
                State = result.Error == BackendErrorCode.VersionMismatch ? ConnectionState.UpdateRequired : ConnectionState.OfflineOffer;
            }
        }
    }

    /// <summary>
    /// Fiches des stores, ouvertes par « Mettre à jour ». À COMPLÉTER PAR L'HUMAIN : vides tant que
    /// l'application n'est pas publiée (identifiants de fiche inconnus) ; vide, le bouton est inactif.
    /// </summary>
    public static class StoreLinks
    {
        public const string AppStore = "";

        public const string GooglePlay = "";

        /// <summary>Fiche de la plateforme ; vide si elle n'est pas encore connue.</summary>
        public static string For(bool iOS) => iOS ? AppStore : GooglePlay;
    }
}
