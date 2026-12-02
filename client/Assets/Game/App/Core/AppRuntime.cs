using System;
using Game.Core.Contracts;
using Game.Presentation;

namespace Game.App
{
    /// <summary>Backend que le build utilise.</summary>
    public enum BackendChoice
    {
        /// <summary><see cref="M2TestBackend"/> : un Soldat par groupe, aucun réseau.</summary>
        M2Test = 0,

        /// <summary>Serveur Nakama de l'asset <c>NakamaConfig</c>.</summary>
        Nakama = 1,
    }

    /// <summary>
    /// Composition pure de l'application autour d'<see cref="AppFlow"/>. Tant que le flux n'a pas
    /// produit de <see cref="Consent"/> (avertissement accepté, caméra accordée), RIEN ne démarre :
    /// ni le monde AR (rig, session AR, donc aucune demande de caméra faite par le plug-in), ni le
    /// backend (aucune authentification, aucun appel réseau). À l'entrée dans l'étape
    /// <see cref="AppStage.Playing"/>, le monde puis le backend sont créés, une fois ; la session
    /// de jeu l'est dès que le monde est prêt (<see cref="Update"/>). Entre les deux, l'application
    /// est sur l'écran de scan (<see cref="WaitingForWorld"/>).
    /// </summary>
    public sealed class AppRuntime
    {
        private readonly Func<IArWorldSource> _startWorld;
        private readonly Func<IBackend> _startBackend;
        private readonly Func<Consent, IArWorldSource, IBackend, GameSession> _startSession;
        private Func<IBackend> _offlineBackend;

        /// <param name="flow">Flux Avertissement → Permissions → Jeu, pas encore démarré ou déjà en cours.</param>
        /// <param name="startWorld">Crée le rig AR et rend son monde. Appelée une fois, après le consentement.</param>
        /// <param name="startBackend">Crée le backend (et lance ses premiers appels). Une fois, après le consentement.</param>
        /// <param name="startSession">Crée la session de jeu, une fois le monde prêt.</param>
        public AppRuntime(
            AppFlow flow,
            Func<IArWorldSource> startWorld,
            Func<IBackend> startBackend,
            Func<Consent, IArWorldSource, IBackend, GameSession> startSession)
        {
            Flow = flow ?? throw new ArgumentNullException(nameof(flow));
            _startWorld = startWorld ?? throw new ArgumentNullException(nameof(startWorld));
            _startBackend = startBackend ?? throw new ArgumentNullException(nameof(startBackend));
            _startSession = startSession ?? throw new ArgumentNullException(nameof(startSession));
            Flow.StageChanged += OnStage;
            OnStage(Flow.Stage);
        }

        public AppFlow Flow { get; }

        /// <summary>Monde AR ; nul avant le consentement.</summary>
        public IArWorldSource World { get; private set; }

        /// <summary>Backend ; nul avant le consentement.</summary>
        public IBackend Backend { get; private set; }

        /// <summary>Session de jeu ; nulle tant que le monde n'est pas prêt.</summary>
        public GameSession Session { get; private set; }

        /// <summary>Consentement donné, monde pas encore prêt : afficher l'écran de scan et sa consigne.</summary>
        public bool WaitingForWorld => World != null && Session == null && !AccountDeleted;

        /// <summary>Écran Démarrage (connexion au serveur), si <see cref="UseConnection"/> l'a branché.</summary>
        public ConnectionScreen Connection { get; private set; }

        /// <summary>Consentement donné, connexion pas encore résolue : afficher l'écran Démarrage.</summary>
        public bool ShowsConnection => WaitingForWorld && Connection != null && !Connection.IsResolved;

        /// <summary>Compte supprimé : plus de session ni de backend, et rien ne redémarre avant que le
        /// joueur choisisse de recommencer (aucun compte recréé sans son geste).</summary>
        public bool AccountDeleted { get; private set; }

        /// <summary>Profil reçu à la connexion, pour la session (expérience, meilleure série) ; nul hors connexion.</summary>
        public PlayerProfile Profile => Connection?.Profile;

        /// <summary>
        /// Branche l'écran Démarrage, avant le consentement : au consentement, la connexion est lancée
        /// sur le backend créé, et la session attend qu'elle soit résolue. Si le joueur choisit le mode
        /// hors connexion, le backend est remplacé par <paramref name="offlineBackend"/> avant la session.
        /// </summary>
        public void UseConnection(ConnectionScreen connection, Func<IBackend> offlineBackend)
        {
            if (World != null)
            {
                throw new InvalidOperationException("La connexion se branche avant le consentement.");
            }

            Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _offlineBackend = offlineBackend ?? throw new ArgumentNullException(nameof(offlineBackend));
        }

        /// <summary>Après la suppression du compte : la session s'arrête, le backend (transport,
        /// session du serveur) est libéré, aucun ne sera recréé.</summary>
        public void StopAfterDeletion()
        {
            AccountDeleted = true;
            (Backend as IDisposable)?.Dispose();
            (Backend, Session) = (null, null);
        }

        /// <summary>Choix du backend : le serveur seulement si une configuration Nakama est présente et
        /// que le mode test M2 n'est pas forcé ; sinon <see cref="BackendChoice.M2Test"/>.</summary>
        public static BackendChoice ChooseBackend(bool hasNakamaConfig, bool m2TestMode)
        {
            return hasNakamaConfig && !m2TestMode ? BackendChoice.Nakama : BackendChoice.M2Test;
        }

        /// <summary>Une image sans temps écoulé.</summary>
        public GameSession Update() => Update(0f);

        /// <summary>Une image : crée la session dès que le monde est prêt et la connexion résolue.</summary>
        /// <returns>La session, ou <c>null</c> avant le consentement ou tant que le monde n'est pas prêt.</returns>
        public GameSession Update(float deltaSeconds)
        {
            if (AccountDeleted)
            {
                return null;
            }

            Connection?.Tick(deltaSeconds);
            if (Session == null && World != null && World.IsReady && (Connection == null || Connection.IsResolved))
            {
                if (Connection?.State == ConnectionState.OfflineChosen)
                {
                    // Le backend du serveur (transport, session) ne servira plus : libéré tout de suite.
                    (Backend as IDisposable)?.Dispose();
                    Backend = _offlineBackend() ?? throw new InvalidOperationException("La fabrique du backend hors connexion a rendu null.");
                }

                Session = _startSession(Flow.Consent, World, Backend)
                    ?? throw new InvalidOperationException("La fabrique de session a rendu null.");
            }

            return Session;
        }

        private void OnStage(AppStage stage)
        {
            if (stage != AppStage.Playing || World != null || AccountDeleted)
            {
                return;
            }

            if (Flow.Consent == null)
            {
                throw new InvalidOperationException("Étape de jeu sans consentement.");
            }

            World = _startWorld() ?? throw new InvalidOperationException("La fabrique du monde AR a rendu null.");
            Backend = _startBackend() ?? throw new InvalidOperationException("La fabrique du backend a rendu null.");
            _ = Connection?.StartAsync(Backend, default);
        }
    }
}
