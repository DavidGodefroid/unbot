using System;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Taille physique du code à l'écran (section 5, étape 2 ; annexe E : « côté en pixels
    /// divisé par la densité de l'écran »). La densité vient du système (<c>Screen.dpi</c>,
    /// qui vaut 0 quand elle est inconnue), corrigée par la table des modèles.
    /// </summary>
    public static class QrPhysicalSize
    {
        /// <summary>Mètres par pouce.</summary>
        public const float MetresPerInch = 0.0254f;

        /// <summary>Densité minimale crédible, en points par pouce. Les téléphones et tablettes
        /// actuels sont entre 130 et 600 environ ; en dessous, la valeur est une valeur par
        /// défaut du système, pas une mesure. NON CHIFFRÉ PAR LA SPEC.</summary>
        public const float MinPlausibleDpi = 100f;

        /// <summary>Densité maximale crédible, en points par pouce. NON CHIFFRÉ PAR LA SPEC.</summary>
        public const float MaxPlausibleDpi = 1000f;

        /// <summary>Vrai si la densité est utilisable pour donner une taille physique.</summary>
        public static bool IsPlausibleDpi(float dpi)
        {
            return dpi >= MinPlausibleDpi && dpi <= MaxPlausibleDpi;
        }

        /// <summary>Côté du code en mètres. Faux si la densité est inconnue ou aberrante, ou
        /// la taille en pixels nulle : le code ne doit alors pas être affiché, faute de taille
        /// connue (ARKit exige la taille physique de l'image de référence).</summary>
        public static bool TryMetres(int pixels, float dpi, out float metres)
        {
            metres = 0f;
            if (pixels <= 0 || !IsPlausibleDpi(dpi))
            {
                return false;
            }

            metres = pixels / dpi * MetresPerInch;
            return true;
        }

        /// <summary>
        /// Pixels par module du code : le plus grand entier tel que le code, zone blanche
        /// comprise, tienne dans <paramref name="fill"/> du petit côté de l'écran. Un nombre
        /// entier garde des modules nets. Zéro si l'écran est trop petit.
        /// </summary>
        /// <param name="screenMinSide">Petit côté de l'écran, en pixels.</param>
        /// <param name="modules">Côté du code en modules, zone blanche comprise.</param>
        /// <param name="fill">Part du petit côté occupée au plus, dans ]0, 1].</param>
        public static int PixelsPerModule(int screenMinSide, int modules, float fill)
        {
            if (screenMinSide <= 0 || modules <= 0 || !(fill > 0f) || fill > 1f)
            {
                throw new ArgumentOutOfRangeException(nameof(screenMinSide), "Taille d'écran, de code ou part hors domaine.");
            }

            return (int)MathF.Floor(screenMinSide * fill / modules);
        }
    }
}
