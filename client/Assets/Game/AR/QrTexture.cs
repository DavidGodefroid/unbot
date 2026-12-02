using Game.AR.Coloc;
using UnityEngine;

namespace Game.AR
{
    /// <summary>
    /// Texture d'un QR code générée par code : modules foncés à 0, fond et zone blanche à 255,
    /// format <c>R8</c> (un octet par pixel), filtrage au plus proche, lisible par le processeur
    /// (exigé par <c>ScheduleAddImageWithValidationJob</c>). La ligne 0 d'une texture Unity est
    /// en bas : la ligne 0 du code est écrite en haut.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ.</para>
    /// </summary>
    public static class QrTexture
    {
        /// <summary>Zone blanche autour du code, en modules (ISO/IEC 18004 : 4).</summary>
        public const int QuietZone = 4;

        /// <summary>Côté de la texture, zone blanche comprise, en modules.</summary>
        public static int Modules(QrCode code) => code.Size + (2 * QuietZone);

        /// <param name="code">Matrice du code.</param>
        /// <param name="pixelsPerModule">Pixels par module, 1 ou plus.</param>
        /// <param name="format"><c>R8</c> par défaut ; <c>RGBA32</c> si la bibliothèque d'images
        /// de référence ne prend pas <c>R8</c>.</param>
        public static Texture2D Create(QrCode code, int pixelsPerModule, TextureFormat format = TextureFormat.R8)
        {
            int side = Modules(code) * pixelsPerModule;
            var texture = new Texture2D(side, side, format, false)
            {
                name = "Unbot QR",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            var pixels = new Color32[side * side];
            for (int y = 0; y < side; y++)
            {
                int row = (side - 1 - y) / pixelsPerModule - QuietZone;
                for (int x = 0; x < side; x++)
                {
                    int column = x / pixelsPerModule - QuietZone;
                    bool dark = row >= 0 && row < code.Size && column >= 0 && column < code.Size && code[row, column];
                    byte v = dark ? (byte)0 : (byte)255;
                    pixels[(y * side) + x] = new Color32(v, v, v, 255);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false); // Garde la copie processeur : texture lisible.
            return texture;
        }
    }
}
