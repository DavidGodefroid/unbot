namespace Game.AR.TierD
{
    /// <summary>
    /// Copie de <c>ARSessionState</c> d'AR Foundation 6.3.5 (mêmes noms, même sens), pour que la
    /// décision reste testable sans Unity. L'adaptateur fait la correspondance nom à nom.
    /// </summary>
    public enum ArSessionStatus
    {
        /// <summary>Disponibilité inconnue : <c>CheckAvailability</c> pas encore lancée.</summary>
        None,

        /// <summary>AR non prise en charge (aussi : aucun chargeur XR actif, réponse inconnue
        /// d'ARCore, installation en échec).</summary>
        Unsupported,

        CheckingAvailability,

        /// <summary>Prise en charge, logiciel à installer ou à mettre à jour. Aussi l'état
        /// rendu par <c>Install</c> quand le joueur refuse l'installation.</summary>
        NeedsInstall,

        Installing,
        Ready,
        SessionInitializing,
        SessionTracking,
    }

    /// <summary>Parcours décidé après le consentement.</summary>
    public enum ArRoute
    {
        /// <summary>Pas encore de réponse : l'appli affiche une attente, jamais un écran noir.</summary>
        Pending,

        /// <summary>AR Foundation disponible : parcours actuel (niveaux A, B, C). Définitif.</summary>
        ArFoundation,

        /// <summary>ARCore installable : l'appli lance l'installation
        /// (<see cref="ArAvailabilityDecider.InstallRequested"/>). Pas définitif.</summary>
        InstallArCore,

        /// <summary>Niveau D (ADR 0016). Définitif.</summary>
        TierD,

        /// <summary>Pas d'AR et niveau D interdit (iOS) : l'appli explique que l'appareil
        /// n'est pas pris en charge. Définitif.</summary>
        Unavailable,
    }

    /// <summary>Pourquoi le parcours AR a été abandonné.</summary>
    public enum ArFallbackReason
    {
        None,
        Unsupported,
        CheckTimedOut,
        InstallDeclined,
        InstallFailed,
        InstallTimedOut,
    }

    /// <summary>
    /// Choisit entre le parcours AR, l'installation d'ARCore et le niveau D (ADR 0016, point 1)
    /// à partir de l'état rapporté par <c>ARSession.state</c>, avec un délai borné. Sans Unity.
    /// <para>Lu dans <c>ARSession.cs</c> 6.3.5 : <c>CheckAvailability</c> passe par
    /// <c>CheckingAvailability</c> puis rend <c>Ready</c>, <c>NeedsInstall</c> (si le fournisseur
    /// sait installer) ou <c>Unsupported</c>, sans délai maximal ; <c>Install</c> passe par
    /// <c>Installing</c> puis rend <c>Ready</c>, <c>NeedsInstall</c> si le joueur refuse
    /// (<c>ErrorUserDeclined</c>) ou <c>Unsupported</c> sur toute autre erreur. Le délai borné est
    /// donc ajouté ici.</para>
    /// </summary>
    public sealed class ArAvailabilityDecider
    {
        double? _checkStart;
        double? _installStart;
        bool _installRequested;
        bool _sawInstalling;

        /// <param name="tierDAllowed">Faux sur iOS : sans AR, le parcours est
        /// <see cref="ArRoute.Unavailable"/> au lieu du niveau D.</param>
        public ArAvailabilityDecider(bool tierDAllowed = true)
        {
            TierDAllowed = tierDAllowed;
        }

        public bool TierDAllowed { get; }

        /// <summary>Attente maximale de la vérification, en secondes depuis le premier
        /// <see cref="Update"/>. Borne technique posée sans mesure, pas un réglage de jeu.</summary>
        public double CheckTimeout { get; set; } = 10.0;

        /// <summary>Attente maximale de l'installation, en secondes depuis sa demande. Le joueur
        /// est alors dans le Play Store : borne large, posée sans mesure.</summary>
        public double InstallTimeout { get; set; } = 300.0;

        public ArRoute Route { get; private set; } = ArRoute.Pending;

        public ArFallbackReason Reason { get; private set; }

        /// <summary>Vrai une fois le parcours AR ou le repli choisi : il ne change plus.</summary>
        public bool IsFinal => Route == ArRoute.ArFoundation || Route == ArRoute.TierD || Route == ArRoute.Unavailable;

        /// <summary>L'appli a lancé <c>ARSession.Install</c>.</summary>
        /// <param name="time">Temps courant, en secondes, croissant.</param>
        public void InstallRequested(double time)
        {
            if (IsFinal)
            {
                return;
            }

            _installRequested = true;
            _installStart ??= time;
        }

        /// <summary>L'installation a échoué hors de l'état rapporté (exception de
        /// <c>Install</c>) : repli immédiat.</summary>
        public void InstallFailed()
        {
            Fallback(ArFallbackReason.InstallFailed);
        }

        /// <summary>Une image.</summary>
        /// <param name="status">État courant de la session AR.</param>
        /// <param name="time">Temps courant, en secondes, croissant, insensible à la pause du jeu.</param>
        /// <returns>Le parcours retenu.</returns>
        public ArRoute Update(ArSessionStatus status, double time)
        {
            if (IsFinal)
            {
                return Route;
            }

            _checkStart ??= time;
            switch (status)
            {
                case ArSessionStatus.Ready:
                case ArSessionStatus.SessionInitializing:
                case ArSessionStatus.SessionTracking:
                    (Route, Reason) = (ArRoute.ArFoundation, ArFallbackReason.None);
                    break;
                case ArSessionStatus.Unsupported:
                    Fallback(_sawInstalling || _installRequested ? ArFallbackReason.InstallFailed : ArFallbackReason.Unsupported);
                    break;
                case ArSessionStatus.Installing:
                    _sawInstalling = true;
                    _installStart ??= time;
                    WaitInstall(time);
                    break;
                case ArSessionStatus.NeedsInstall:
                    if (_sawInstalling)
                    {
                        Fallback(ArFallbackReason.InstallDeclined);
                    }
                    else if (_installRequested)
                    {
                        WaitInstall(time);
                    }
                    else
                    {
                        Route = ArRoute.InstallArCore;
                    }

                    break;
                default:
                    if (time - _checkStart.Value >= CheckTimeout)
                    {
                        Fallback(ArFallbackReason.CheckTimedOut);
                    }

                    break;
            }

            return Route;
        }

        void WaitInstall(double time)
        {
            Route = ArRoute.Pending;
            if (time - _installStart.Value >= InstallTimeout)
            {
                Fallback(ArFallbackReason.InstallTimedOut);
            }
        }

        void Fallback(ArFallbackReason reason)
        {
            if (IsFinal)
            {
                return;
            }

            Route = TierDAllowed ? ArRoute.TierD : ArRoute.Unavailable;
            Reason = reason;
        }
    }
}
