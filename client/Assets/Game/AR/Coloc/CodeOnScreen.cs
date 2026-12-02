using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Pose du code affiché sur l'écran de l'hôte, dans le repère de l'hôte, à partir de la pose
    /// de sa caméra AR (annexe E : « P_H vaut la pose de la caméra de l'hôte, décalée jusqu'au
    /// centre de son écran »). Deux corrections :
    /// <list type="bullet">
    /// <item>le décalage, en mètres, entre la caméra et le centre du code, exprimé dans les
    /// axes de la caméra : caméra vers centre de l'écran (table par modèle,
    /// <c>DeviceOffsets.json</c>), plus centre de l'écran vers centre du code (mise en
    /// page de l'affichage) ;</item>
    /// <item>le changement d'axes de la caméra vers ceux d'une image suivie.</item>
    /// </list>
    /// <para>Axes de la caméra (Unity, appareil en portrait) : X vers la droite de l'écran, Y
    /// vers son haut, Z vers l'avant, c'est-à-dire hors du dos du téléphone. L'écran regarde
    /// donc vers -Z.</para>
    /// <para>Axes d'une image suivie, SUPPOSÉS (non lus dans les sources d'AR Foundation 6.3.5,
    /// à constater au test sur deux téléphones) : centre de l'image, X vers la droite de
    /// l'image, Z vers son haut, Y normal à l'image, côté de celui qui la regarde. C'est la
    /// convention que suivent les plans posés sur une image par les exemples d'AR Foundation.
    /// Une erreur ici se voit tout de suite : un quart ou un demi-tour d'écart, pas quelques
    /// centimètres. Elle se corrige dans <see cref="CameraToImage"/> seulement.</para>
    /// </summary>
    public static class CodeOnScreen
    {
        /// <summary>
        /// Rotation qui exprime les axes de l'image dans ceux de la caméra : X image = X caméra,
        /// Y image (normale vers le spectateur) = -Z caméra, Z image (haut) = Y caméra.
        /// </summary>
        public static readonly Quaternion CameraToImage = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            1f, 0f, 0f, 0f,
            0f, 0f, -1f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 0f, 1f)));

        /// <summary>Pose du code dans le repère de l'hôte.</summary>
        /// <param name="camera">Pose de la caméra AR de l'hôte, dans son repère.</param>
        /// <param name="cameraToScreenCenter">Centre de l'écran vu de la caméra, axes de la
        /// caméra, en mètres.</param>
        /// <param name="screenCenterToCode">Centre du code vu du centre de l'écran, en mètres,
        /// X vers la droite et Y vers le haut de l'écran.</param>
        public static Pose CodePose(Pose camera, Vector3 cameraToScreenCenter, Vector2 screenCenterToCode)
        {
            Vector3 local = cameraToScreenCenter + new Vector3(screenCenterToCode.X, screenCenterToCode.Y, 0f);
            Vector3 position = camera.Position + Vector3.Transform(local, camera.Rotation);
            return new Pose(position, Quaternion.Normalize(camera.Rotation * CameraToImage));
        }
    }
}
