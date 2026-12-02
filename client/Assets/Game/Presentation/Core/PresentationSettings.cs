namespace Game.Presentation
{
    /// <summary>Réglages d'affichage : ni règle de jeu ni équilibrage (ceux-là viennent de
    /// <c>balance/</c>), seulement des durées et des tailles d'interface.</summary>
    public sealed class PresentationSettings
    {
        /// <summary>Durée d'affichage d'une flèche blanche de dégât reçu, en secondes.</summary>
        public float DamageArrowSeconds { get; set; } = 1.5f;

        /// <summary>Durée d'affichage du rappel de pause, en secondes.</summary>
        public float BreakReminderSeconds { get; set; } = 8f;

        /// <summary>Rayon minimal du réticule, en fraction de la demi-hauteur de l'écran : il
        /// reste visible quand la dispersion est nulle.</summary>
        public float ReticleMinRadius { get; set; } = 0.02f;

        /// <summary>Marge des flèches par rapport au bord de l'écran, en fraction de la demi-largeur
        /// et de la demi-hauteur.</summary>
        public float ArrowEdgeMargin { get; set; } = 0.1f;

        /// <summary>Volume des tirs sur haut-parleur, en fraction du volume réglé (section 7 : réduit
        /// par défaut, plein avec des écouteurs). Valeur d'interface proposée, à régler à l'écoute.</summary>
        public float SpeakerShotVolume { get; set; } = 0.5f;

        /// <summary>Durée d'affichage d'un message bref (niveau, déblocage, objet ramassé), en secondes.</summary>
        public float ToastSeconds { get; set; } = 2.5f;

        /// <summary>Délai sans réponse du serveur avant de proposer le mode hors connexion (annexe C,
        /// écran Démarrage : 5 s).</summary>
        public float OfflineOfferSeconds { get; set; } = 5f;
    }
}
