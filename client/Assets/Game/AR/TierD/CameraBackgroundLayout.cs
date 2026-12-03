using System;
using System.Numerics;

namespace Game.AR.TierD
{
    /// <summary>Transformation affine des coordonnées de texture : u = A·x + B·y + C, v = D·x + E·y + F.</summary>
    public readonly struct UvAffine
    {
        public UvAffine(float a, float b, float c, float d, float e, float f)
        {
            (A, B, C, D, E, F) = (a, b, c, d, e, f);
        }

        public float A { get; }
        public float B { get; }
        public float C { get; }
        public float D { get; }
        public float E { get; }
        public float F { get; }

        public Vector2 Apply(Vector2 p) => new Vector2((A * p.X) + (B * p.Y) + C, (D * p.X) + (E * p.Y) + F);
    }

    /// <summary>
    /// Fond caméra du niveau D (ADR 0016) : passe d'un point de l'écran, (0, 0) en bas à gauche et
    /// (1, 1) en haut à droite, au point de l'image <c>WebCamTexture</c> à y afficher. L'image est
    /// tournée de <c>videoRotationAngle</c> degrés dans le sens horaire, retournée verticalement
    /// si <c>videoVerticallyMirrored</c> (dans le repère de l'image, avant la rotation), puis
    /// agrandie pour couvrir tout l'écran, centrée, l'excédent coupé. Sans Unity.
    /// <para>Sens de ces deux propriétés : documentation de Unity, injoignable dans cette
    /// session ; les sources 6000.3.29f1 (<c>UnityEngineWebCamTexture.bindings.cs</c>) ne donnent
    /// que leurs signatures. À constater sur appareil : image droite, sans miroir, en portrait.</para>
    /// </summary>
    public static class CameraBackgroundLayout
    {
        /// <param name="textureWidth">Largeur de l'image de la caméra, en pixels.</param>
        /// <param name="textureHeight">Hauteur de l'image de la caméra, en pixels.</param>
        /// <param name="rotationClockwiseDegrees"><c>videoRotationAngle</c>, arrondi au quart de tour.</param>
        /// <param name="verticallyMirrored"><c>videoVerticallyMirrored</c>.</param>
        /// <param name="screenWidth">Largeur de l'écran, en pixels.</param>
        /// <param name="screenHeight">Hauteur de l'écran, en pixels.</param>
        public static UvAffine Compute(
            int textureWidth, int textureHeight, int rotationClockwiseDegrees, bool verticallyMirrored, int screenWidth, int screenHeight)
        {
            if (textureWidth <= 0 || textureHeight <= 0 || screenWidth <= 0 || screenHeight <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(textureWidth), "Dimensions nulles.");
            }

            int quarters = ((int)MathF.Round(rotationClockwiseDegrees / 90f) % 4 + 4) % 4;
            bool sideways = quarters % 2 == 1;
            float shownAspect = sideways ? (float)textureHeight / textureWidth : (float)textureWidth / textureHeight;
            float screenAspect = (float)screenWidth / screenHeight;
            float fx = screenAspect < shownAspect ? screenAspect / shownAspect : 1f;
            float fy = screenAspect < shownAspect ? 1f : shownAspect / screenAspect;

            Vector2 Map(Vector2 screen)
            {
                // Point de l'image affichée, puis rotation inverse, puis retournement.
                var shown = new Vector2(0.5f + ((screen.X - 0.5f) * fx), 0.5f + ((screen.Y - 0.5f) * fy));
                Vector2 t = shown;
                for (int i = 0; i < quarters; i++)
                {
                    // Un quart de tour horaire envoie (u, v) en (v, 1 - u) : on remonte.
                    t = new Vector2(1f - t.Y, t.X);
                }

                return verticallyMirrored ? new Vector2(t.X, 1f - t.Y) : t;
            }

            Vector2 o = Map(Vector2.Zero);
            Vector2 x = Map(Vector2.UnitX) - o;
            Vector2 y = Map(Vector2.UnitY) - o;
            return new UvAffine(x.X, y.X, o.X, x.Y, y.Y, o.Y);
        }
    }
}
