using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Transformation rigide réduite à une rotation autour de l'axe vertical (lacet) et une
    /// translation : passage du repère local d'un joueur J au repère de l'escouade H (celui de
    /// l'hôte). Les deux repères étant alignés sur la gravité (Y vers le haut, annexe E), toute
    /// inclinaison relative mesurée n'est que du bruit : elle est retirée (annexe E,
    /// « Calcul de la colocalisation »).
    /// </summary>
    public readonly struct YawTransform
    {
        public YawTransform(float yaw, Vector3 translation)
        {
            Yaw = yaw;
            Translation = translation;
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        }

        public static YawTransform Identity => new YawTransform(0f, Vector3.Zero);

        /// <summary>Angle de lacet, en radians, sens de <c>Quaternion.CreateFromAxisAngle(UnitY, …)</c>.</summary>
        public float Yaw { get; }

        public Vector3 Translation { get; }

        public Quaternion Rotation { get; }

        public Vector3 Apply(Vector3 point)
        {
            return Vector3.Transform(point, Rotation) + Translation;
        }

        public Vector3 ApplyInverse(Vector3 point)
        {
            return Vector3.Transform(point - Translation, Quaternion.Conjugate(Rotation));
        }

        public Pose Apply(Pose pose)
        {
            return new Pose(Apply(pose.Position), Quaternion.Normalize(Rotation * pose.Rotation));
        }

        public Pose ApplyInverse(Pose pose)
        {
            return new Pose(ApplyInverse(pose.Position), Quaternion.Normalize(Quaternion.Conjugate(Rotation) * pose.Rotation));
        }

        /// <summary>
        /// Transformation complète du repère J vers le repère H qui envoie la pose du code vue
        /// par J (<paramref name="codeInJ"/>) sur sa pose dans H (<paramref name="codeInH"/>) :
        /// T = P_H × inverse(P_J). Renvoie la rotation de T ; sa translation s'en déduit.
        /// </summary>
        public static Quaternion FullRotation(Pose codeInH, Pose codeInJ)
        {
            return Quaternion.Normalize(codeInH.Rotation * Quaternion.Conjugate(codeInJ.Rotation));
        }

        /// <summary>
        /// T = P_H × inverse(P_J) projetée sur un lacet seul. La translation est recalculée avec
        /// ce lacet pour que le centre du code tombe exactement sur sa position dans H.
        /// </summary>
        /// <param name="codeInH">Pose du code dans le repère de l'hôte.</param>
        /// <param name="codeInJ">Pose du même code dans le repère du joueur.</param>
        /// <param name="tilt">Inclinaison retirée, en vecteur de rotation (axe horizontal fois
        /// angle, en radians) : la part de la rotation de T qui n'est pas autour de Y. Proche
        /// de zéro si les deux repères sont alignés sur la gravité et la mesure saine.</param>
        public static YawTransform FromCodePoses(Pose codeInH, Pose codeInJ, out Vector3 tilt)
        {
            Quaternion full = FullRotation(codeInH, codeInJ);
            float yaw = YawOf(full, out tilt);
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            return new YawTransform(yaw, codeInH.Position - Vector3.Transform(codeInJ.Position, rotation));
        }

        /// <summary>Lacet d'une rotation ; <paramref name="tilt"/> est l'angle du reste, dans [0, π].</summary>
        public static float YawOf(Quaternion rotation, out float tilt)
        {
            float yaw = YawOf(rotation, out Vector3 tiltVector);
            tilt = tiltVector.Length();
            return yaw;
        }

        /// <summary>
        /// Lacet d'une rotation par décomposition « torsion autour de Y, puis reste » :
        /// rotation = reste × torsion, la torsion étant la projection du quaternion sur
        /// (0, y, 0, w). Le reste n'a pas de composante en Y.
        /// </summary>
        /// <param name="rotation">Rotation quelconque.</param>
        /// <param name="tiltVector">Reste (inclinaison) en vecteur de rotation : axe horizontal
        /// fois angle, en radians, angle dans [0, π]. Se moyenne sur plusieurs images.</param>
        /// <returns>Lacet en radians, dans ]-π, π].</returns>
        public static float YawOf(Quaternion rotation, out Vector3 tiltVector)
        {
            Quaternion q = Quaternion.Normalize(rotation);
            float norm = MathF.Sqrt((q.Y * q.Y) + (q.W * q.W));
            if (norm < 1e-6f)
            {
                // Retournement de 180° autour d'un axe horizontal : aucun lacet défini.
                tiltVector = MathF.PI * Vector3.Normalize(new Vector3(q.X, 0f, q.Z));
                return 0f;
            }

            var twist = new Quaternion(0f, q.Y / norm, 0f, q.W / norm);
            Quaternion swing = q * Quaternion.Conjugate(twist);
            var axis = new Vector3(swing.X, 0f, swing.Z);
            float sin = axis.Length();
            tiltVector = sin < 1e-9f ? Vector3.Zero : axis * (2f * MathF.Atan2(sin, MathF.Abs(swing.W)) / sin);
            return WrapAngle(2f * MathF.Atan2(twist.Y, twist.W));
        }

        /// <summary>Ramène un angle dans ]-π, π].</summary>
        public static float WrapAngle(float angle)
        {
            float a = MathF.IEEERemainder(angle, 2f * MathF.PI);
            return a <= -MathF.PI ? a + (2f * MathF.PI) : a;
        }
    }
}
