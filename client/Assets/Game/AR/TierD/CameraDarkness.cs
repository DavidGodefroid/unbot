using System;

namespace Game.AR.TierD
{
    /// <summary>
    /// Luminance moyenne d'une image RGBA 8 bits, mesurée sur une grille réduite de pixels
    /// (ADR 0016, point 10) : rien n'est gardé, seul le nombre sort. Luma Rec. 709 sur les valeurs
    /// codées, de 0 à 1. Sans Unity.
    /// </summary>
    public static class LuminanceMeter
    {
        /// <param name="rgba">Pixels, 4 octets chacun (r, g, b, a), ligne après ligne.</param>
        /// <param name="width">Largeur, en pixels.</param>
        /// <param name="height">Hauteur, en pixels.</param>
        /// <param name="samplesPerSide">Côté de la grille réduite, en pixels lus.</param>
        /// <returns>Luminance moyenne, ou <c>null</c> si l'image est vide ou incomplète.</returns>
        public static float? Average(ReadOnlySpan<byte> rgba, int width, int height, int samplesPerSide)
        {
            if (width <= 0 || height <= 0 || samplesPerSide <= 0 || rgba.Length < (long)width * height * 4)
            {
                return null;
            }

            int nx = Math.Min(samplesPerSide, width);
            int ny = Math.Min(samplesPerSide, height);
            double sum = 0.0;
            for (int j = 0; j < ny; j++)
            {
                int row = (int)(((j + 0.5) * height) / ny);
                for (int i = 0; i < nx; i++)
                {
                    int index = ((row * width) + (int)(((i + 0.5) * width) / nx)) * 4;
                    sum += (0.2126 * rgba[index]) + (0.7152 * rgba[index + 1]) + (0.0722 * rgba[index + 2]);
                }
            }

            return (float)(sum / (255.0 * nx * ny));
        }
    }

    /// <summary>
    /// Pause « caméra masquée ou trop sombre » du niveau D (ADR 0016, point 10) : la luminance
    /// reste sous <see cref="TierDSettings.MinLuminance"/> pendant
    /// <see cref="TierDSettings.DarkSeconds"/>. Une mesure au-dessus du seuil lève la condition ;
    /// sans mesure, rien ne change. La reprise du jeu reste celle de la pause de sécurité. Sans Unity.
    /// </summary>
    public sealed class CameraDarkGate
    {
        readonly float _min;
        readonly float _duration;
        double _darkSince = double.NaN;

        public CameraDarkGate(TierDSettings settings)
        {
            TierDSettings valid = settings.ValidatedCopy();
            (_min, _duration) = (valid.MinLuminance, valid.DarkSeconds);
        }

        /// <summary>Vrai quand la caméra est jugée masquée.</summary>
        public bool IsDark { get; private set; }

        /// <param name="time">Instant de la mesure, en secondes, croissant.</param>
        /// <param name="luminance">Luminance moyenne, ou <c>null</c> sans nouvelle image.</param>
        public void Update(double time, float? luminance)
        {
            if (!luminance.HasValue || float.IsNaN(luminance.Value))
            {
                return;
            }

            if (luminance.Value >= _min)
            {
                _darkSince = double.NaN;
                IsDark = false;
                return;
            }

            if (double.IsNaN(_darkSince))
            {
                _darkSince = time;
            }

            IsDark = time - _darkSince >= _duration;
        }
    }
}
