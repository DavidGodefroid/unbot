using System;
using System.Numerics;

namespace Game.AR.TierD
{
    /// <summary>
    /// Passe l'orientation d'un capteur fusionné Android (Rotation Vector ou Game Rotation Vector)
    /// à l'orientation de la caméra du jeu, téléphone tenu en portrait. Sans Unity.
    /// <para>Repère du capteur (documentation Android de <c>SensorEvent.values</c>, citée dans
    /// <c>AndroidSensors.cs</c> de l'Input System 1.19.0) : X vers la droite de l'écran, Y vers le
    /// haut de l'écran, Z sortant de l'écran, main droite. Le quaternion fait passer de ce repère à
    /// celui du monde : X à l'est, Y au nord, Z vers le haut (pour le Game Rotation Vector, le
    /// cap de X et Y est arbitraire). L'Input System 1.19.0 le rend tel quel, après avoir
    /// recalculé <c>w</c> (<c>AndroidCompensateRotationProcessor</c>) et sans correction en
    /// portrait (<c>CompensateRotationProcessor</c> : identité pour <c>Portrait</c>).</para>
    /// <para>Repère du jeu, celui de Unity : X à droite, Y vers le haut, Z devant, main gauche.
    /// La caméra arrière regarde vers -Z du téléphone ; le haut de l'image est +Y du téléphone.
    /// Le monde du capteur devient (est, haut, nord) : le changement de main est ce
    /// changement d'axes.</para>
    /// </summary>
    public static class DeviceAttitude
    {
        /// <summary>Orientation de la caméra du jeu ; <c>null</c> si le quaternion n'est pas
        /// utilisable (non numérique ou nul).</summary>
        public static Quaternion? ToGame(Quaternion sensor)
        {
            float lengthSquared = sensor.LengthSquared();
            if (float.IsNaN(lengthSquared) || float.IsInfinity(lengthSquared) || lengthSquared < 1e-6f)
            {
                return null;
            }

            Quaternion q = Quaternion.Normalize(sensor);
            Vector3 right = ToGameAxes(Vector3.Transform(Vector3.UnitX, q));
            Vector3 up = ToGameAxes(Vector3.Transform(Vector3.UnitY, q));
            Vector3 forward = ToGameAxes(Vector3.Transform(-Vector3.UnitZ, q));

            // System.Numerics multiplie un vecteur ligne par la matrice : chaque ligne est l'image
            // d'un axe de la caméra.
            var basis = new Matrix4x4(
                right.X, right.Y, right.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                forward.X, forward.Y, forward.Z, 0f,
                0f, 0f, 0f, 1f);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
        }

        /// <summary>Cap d'une orientation du jeu, en radians autour de +Y, 0 face à +Z, positif
        /// vers +X. Pris sur l'axe de visée, ou sur le haut de l'image si l'on vise à la
        /// verticale.</summary>
        public static float Heading(Quaternion rotation)
        {
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, rotation);
            if ((forward.X * forward.X) + (forward.Z * forward.Z) < 1e-4f)
            {
                forward = Vector3.Transform(Vector3.UnitY, rotation) * -forward.Y;
            }

            return MathF.Atan2(forward.X, forward.Z);
        }

        static Vector3 ToGameAxes(Vector3 eastNorthUp) => new Vector3(eastNorthUp.X, eastNorthUp.Z, eastNorthUp.Y);
    }
}
