using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Occupancy
{
    /// <summary>
    /// Image de profondeur sous une forme neutre, sans type AR Foundation. Les tableaux sont
    /// rangés ligne par ligne, la ligne 0 en haut de l'image et la colonne 0 à gauche. Le modèle
    /// est un sténopé : le pixel (u, v) de profondeur d voit le point
    /// ((u + 0,5 - cx) / fx · d, -(v + 0,5 - cy) / fy · d, d) du repère de l'image, où +X pointe
    /// vers la droite de l'image, +Y vers son haut et +Z vers la scène.
    /// </summary>
    public readonly struct DepthFrame
    {
        /// <param name="depth">Profondeurs en mètres, le long de l'axe optique (pas la distance
        /// au centre optique). Au moins <paramref name="width"/> × <paramref name="height"/> valeurs.</param>
        /// <param name="confidence">Une <see cref="DepthConfidence"/> par pixel, ou <c>null</c>
        /// si la source n'en donne pas : toutes les mesures sont alors retenues.</param>
        /// <param name="width">Largeur de l'image, en pixels.</param>
        /// <param name="height">Hauteur de l'image, en pixels.</param>
        /// <param name="fx">Focale horizontale, en pixels de cette image.</param>
        /// <param name="fy">Focale verticale, en pixels de cette image.</param>
        /// <param name="cx">Abscisse du point principal, en pixels de cette image.</param>
        /// <param name="cy">Ordonnée du point principal, en pixels depuis le haut.</param>
        /// <param name="imagePose">Pose du repère de l'image dans celui de la grille, au moment
        /// de la prise de vue. L'adaptateur y inclut la rotation entre le capteur et l'écran.</param>
        public DepthFrame(
            float[] depth,
            byte[] confidence,
            int width,
            int height,
            float fx,
            float fy,
            float cx,
            float cy,
            Pose imagePose)
        {
            Depth = depth;
            Confidence = confidence;
            Width = width;
            Height = height;
            Fx = fx;
            Fy = fy;
            Cx = cx;
            Cy = cy;
            ImagePose = imagePose;
        }

        public float[] Depth { get; }

        public byte[] Confidence { get; }

        public int Width { get; }

        public int Height { get; }

        public float Fx { get; }

        public float Fy { get; }

        public float Cx { get; }

        public float Cy { get; }

        public Pose ImagePose { get; }

        /// <summary>
        /// Pose du repère de l'image à partir de celle de la caméra d'affichage (+X à droite de
        /// l'écran, +Y vers son haut, +Z vers la scène) quand l'image du capteur doit être tournée
        /// de <paramref name="clockwiseQuarterTurns"/> quarts de tour dans le sens horaire pour
        /// apparaître droite à l'écran. Avec 1, la droite de l'image est le bas de l'écran.
        /// </summary>
        public static Pose ImagePoseFromCamera(Pose camera, int clockwiseQuarterTurns)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -clockwiseQuarterTurns * MathF.PI / 2f);
            return new Pose(camera.Position, Quaternion.Normalize(camera.Rotation * turn));
        }
    }
}
