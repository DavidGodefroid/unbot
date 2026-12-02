namespace Game.Presentation
{
    /// <summary>Couleur sRGB non linéaire, composantes de 0 à 1, alpha compris. Sans Unity.</summary>
    public readonly struct Rgba
    {
        public Rgba(float r, float g, float b, float a = 1f)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        public float R { get; }
        public float G { get; }
        public float B { get; }
        public float A { get; }
    }

    /// <summary>
    /// Couleurs du HUD (annexe C : textes blancs sur fond sombre translucide, accent orange ;
    /// section 7 : laser et barre de vie lisibles pour les daltoniens). Une seule source pour les
    /// vues ; <c>ColorVisionTests</c> vérifie, sous simulation des trois dichromasies et de
    /// l'achromatopsie, que chaque paire qui porte une information se distingue par la luminance,
    /// pas par la teinte seule, et que le texte reste lisible sur une image caméra blanche.
    /// </summary>
    public static class HudPalette
    {
        /// <summary>Textes et flèche blanche (dégât reçu).</summary>
        public static readonly Rgba Text = new Rgba(1f, 1f, 1f);

        /// <summary>Texte posé sur l'accent orange (bouton de tir) : sombre, le blanc n'y atteint pas 3:1.</summary>
        public static readonly Rgba TextOnAccent = new Rgba(0.05f, 0.05f, 0.06f);

        /// <summary>Fond des panneaux, des écrans modaux et des plaques de texte posées sur la caméra.
        /// Opaque à 85 % : texte blanc au-dessus de 4,5:1 même sur un mur blanc (était 55 %, 2,1:1).</summary>
        public static readonly Rgba Panel = new Rgba(0f, 0f, 0f, 0.85f);

        /// <summary>Accent orange (bouton de tir, sélection, zoom).</summary>
        public static readonly Rgba Accent = new Rgba(1f, 0.55f, 0.1f);

        /// <summary>Flèche rouge : robot en Visée. Assez sombre pour rester à 3:1 du blanc des
        /// flèches de dégât pour un deutéranope (1 ; 0,2 ; 0,15 donnait 2,99:1).</summary>
        public static readonly Rgba AimArrow = new Rgba(0.95f, 0.15f, 0.1f);

        /// <summary>Contour extérieur opaque de toutes les flèches et de la marque de visée dans le
        /// cadre : noir, visible sur tout fond clair ou gris (la flèche rouge seule tombait à 1,04:1
        /// sur un gris moyen).</summary>
        public static readonly Rgba ArrowOutline = new Rgba(0f, 0f, 0f);

        /// <summary>Liseré intérieur opaque de la flèche rouge et de la marque de visée, entre le
        /// rouge et le contour noir : blanc, visible sur tout fond sombre (le rouge n'atteint pas 3:1
        /// sur un fond sombre non noir pour un protanope, ni sur un gris clair).</summary>
        public static readonly Rgba AimArrowInnerOutline = new Rgba(1f, 1f, 1f);

        /// <summary>Épaisseur du contour des flèches, en pixels de l'interface.</summary>
        public const float ArrowOutlineWidth = 2f;

        /// <summary>Remplissage de la barre de vie (cyan très clair) ; son rail est <see cref="Panel"/>.
        /// Le cyan d'avant (0,2 ; 0,85 ; 1) tombait à 2,88:1 du rail pour un deutéranope.</summary>
        public static readonly Rgba HealthFill = new Rgba(0.45f, 0.95f, 1f);

        /// <summary>Laser de visée des robots : jaune, celui de <c>Materials/RobotLaser.mat</c>
        /// (<c>_BaseColor</c>). À changer aux deux endroits.</summary>
        public static readonly Rgba Laser = new Rgba(1f, 0.85f, 0.05f);

        /// <summary>Halo sombre dessiné derrière le laser : le jaune seul ne fait que 1,3 à 1,5:1 sur
        /// un fond clair.</summary>
        public static readonly Rgba LaserHalo = new Rgba(0.05f, 0.04f, 0.02f);

        /// <summary>Largeur du halo rapportée à celle du laser.</summary>
        public const float LaserHaloWidthScale = 3f;

        /// <summary>Métal sombre des robots (<c>SceneShapes.DarkMetal</c>), sur lequel le laser part.</summary>
        public static readonly Rgba RobotMetal = new Rgba(0.16f, 0.17f, 0.19f);
    }
}
