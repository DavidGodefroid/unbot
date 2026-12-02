using System;

namespace Game.App
{
    /// <summary>Stockage clé/valeur persistant (PlayerPrefs dans Unity, dictionnaire en test).</summary>
    public interface IKeyValueStore
    {
        bool TryRead(string key, out string value);

        void Write(string key, string value);
    }

    /// <summary>Étapes de l'application avant le jeu (section 4, « États de l'application » ;
    /// annexe C, écrans « Avertissement » et « Permissions »).</summary>
    public enum AppStage
    {
        Boot = 0,

        /// <summary>Avertissement de sécurité : au premier lancement et après chaque mise à jour.</summary>
        Warning = 1,

        /// <summary>Explication, puis demande système de la caméra.</summary>
        Permissions = 2,

        /// <summary>Caméra refusée : écran bloquant avec lien vers les réglages.</summary>
        CameraDenied = 3,

        /// <summary>Consentement obtenu : la session de jeu (scan puis combat) peut être construite.</summary>
        Playing = 4,
    }

    /// <summary>Preuve que l'avertissement est accepté et la caméra accordée : seule
    /// <see cref="AppFlow"/> en crée une, et <c>GameSession</c> l'exige.</summary>
    public sealed class Consent
    {
        internal Consent(string warningVersion, bool locationGranted)
        {
            WarningVersion = warningVersion;
            LocationGranted = locationGranted;
        }

        public string WarningVersion { get; }

        /// <summary>Faux dans ce lot (M2) : pas de localisation, cellule vide, menace par défaut.</summary>
        public bool LocationGranted { get; }
    }

    /// <summary>
    /// Machine d'états pure : Démarrage → Avertissement → Permissions → Jeu. La version
    /// d'avertissement acceptée est mémorisée : l'écran revient quand la version de l'application
    /// change (section 7 : « après chaque mise à jour ») ou quand celle de son contenu change
    /// (<c>SafetyWarning.ContentHash()</c>, empreinte des textes : un texte corrigé est relu même sans
    /// mise à jour, sans version à changer à la main). Le <see cref="Consent"/> n'existe qu'à l'étape <see cref="AppStage.Playing"/> ; c'est
    /// <see cref="AppRuntime"/> qui, à cette étape seulement, crée le rig AR (dont la session
    /// demanderait sinon la caméra elle-même, par-dessus l'avertissement) et le backend (aucune
    /// authentification ni aucun appel réseau avant). Ce flux ne démarre rien lui-même.
    /// </summary>
    public sealed class AppFlow
    {
        /// <summary>Clé du stockage : version de l'application dont l'avertissement a été accepté.</summary>
        public const string AcceptedWarningKey = "unbot.warning.accepted_version";

        /// <summary>Clé du stockage : version du contenu de l'avertissement accepté.</summary>
        public const string AcceptedWarningContentKey = "unbot.warning.accepted_content";

        private readonly IKeyValueStore _store;
        private readonly string _version;
        private readonly string _content;

        /// <param name="store">Stockage persistant.</param>
        /// <param name="appVersion">Version de l'application : une nouvelle version remontre l'avertissement.</param>
        /// <param name="warningContentVersion">Version du contenu de l'avertissement ; par défaut (<c>null</c>)
        /// l'empreinte de ses textes, <c>SafetyWarning.ContentHash()</c> : tout texte modifié le remontre.</param>
        public AppFlow(IKeyValueStore store, string appVersion, string warningContentVersion = null)
        {
            _content = warningContentVersion ?? Game.Presentation.SafetyWarning.ContentHash();
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _version = string.IsNullOrEmpty(appVersion) ? throw new ArgumentException("Version vide.", nameof(appVersion)) : appVersion;
        }

        public AppStage Stage { get; private set; }

        /// <summary>Présent seulement à l'étape <see cref="AppStage.Playing"/>.</summary>
        public Consent Consent { get; private set; }

        /// <summary>L'avertissement de cette version est accepté : condition d'une connexion demandée
        /// depuis les réglages hors session (export, suppression ; ADR 0009 point 2).</summary>
        public bool WarningAccepted => _store.TryRead(AcceptedWarningKey, out string stored) && stored == _version
            && _store.TryRead(AcceptedWarningContentKey, out string content) && content == _content;

        /// <summary>Vrai tant que la demande système de la caméra doit être faite (une seule fois par passage).</summary>
        public bool ShouldRequestCamera { get; private set; }

        public event Action<AppStage> StageChanged;

        /// <param name="cameraAlreadyGranted">La caméra est déjà accordée (lancement suivant).</param>
        public void Start(bool cameraAlreadyGranted)
        {
            Require(AppStage.Boot);
            if (!WarningAccepted)
            {
                MoveTo(AppStage.Warning);
            }
            else
            {
                AfterWarning(cameraAlreadyGranted);
            }
        }

        /// <summary>Bouton « J'ai compris ».</summary>
        public void AcceptWarning(bool cameraAlreadyGranted)
        {
            Require(AppStage.Warning);
            _store.Write(AcceptedWarningKey, _version);
            _store.Write(AcceptedWarningContentKey, _content);
            AfterWarning(cameraAlreadyGranted);
        }

        /// <summary>Bouton « Continuer » de l'écran d'explication : la vue lance la demande système.</summary>
        public void ConfirmCameraExplanation()
        {
            Require(AppStage.Permissions);
            ShouldRequestCamera = true;
        }

        /// <summary>Réponse de la demande système.</summary>
        public void OnCameraPermission(bool granted)
        {
            if (Stage != AppStage.Permissions && Stage != AppStage.CameraDenied)
            {
                throw new InvalidOperationException($"Réponse de permission inattendue à l'étape {Stage}.");
            }

            ShouldRequestCamera = false;
            if (granted)
            {
                Consent = new Consent(_version, locationGranted: false);
                MoveTo(AppStage.Playing);
            }
            else
            {
                MoveTo(AppStage.CameraDenied);
            }
        }

        /// <summary>Demande système fermée sans réponse (Android : <c>PermissionRequestDismissed</c>) :
        /// retour à l'écran d'explication, d'où le joueur peut relancer la demande.</summary>
        public void OnCameraRequestDismissed()
        {
            Require(AppStage.Permissions);
            ShouldRequestCamera = false;
            StageChanged?.Invoke(Stage);
        }

        /// <summary>Retour de l'application au premier plan depuis les réglages.</summary>
        public void OnResumedFromSettings(bool cameraGranted)
        {
            if (Stage == AppStage.CameraDenied && cameraGranted)
            {
                OnCameraPermission(true);
            }
        }

        private void AfterWarning(bool cameraAlreadyGranted)
        {
            if (cameraAlreadyGranted)
            {
                MoveTo(AppStage.Permissions);
                OnCameraPermission(true);
            }
            else
            {
                MoveTo(AppStage.Permissions);
            }
        }

        private void Require(AppStage stage)
        {
            if (Stage != stage)
            {
                throw new InvalidOperationException($"Transition interdite depuis {Stage} (attendu : {stage}).");
            }
        }

        private void MoveTo(AppStage stage)
        {
            Stage = stage;
            StageChanged?.Invoke(stage);
        }
    }
}
