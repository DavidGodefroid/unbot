using System;
using System.Numerics;
using Game.AR.Coloc;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Scène de colocalisation de test.</summary>
    static class ColocTestKit
    {
        public const float Degree = MathF.PI / 180f;

        /// <summary>Transformation J vers H de référence : 37° de lacet, translation quelconque.</summary>
        public static readonly YawTransform TrueJToH = new YawTransform(37f * Degree, new Vector3(2.3f, -0.4f, -1.7f));

        /// <summary>
        /// Pose exacte du code dans le repère de l'hôte : écran d'un téléphone tenu droit à
        /// 1,24 m, tourné de 120° et penché en arrière de 10°. La rotation finale de -90° autour
        /// de X passe des axes de la caméra à ceux d'une image (normale vers le spectateur).
        /// </summary>
        public static Pose CodeInH()
        {
            Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 120f * Degree)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -10f * Degree)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -90f * Degree);
            return new Pose(new Vector3(0.4f, 1.24f, -0.9f), Quaternion.Normalize(rotation));
        }

        /// <summary>Pose exacte du même code dans le repère du joueur.</summary>
        public static Pose CodeInJ()
        {
            return TrueJToH.ApplyInverse(CodeInH());
        }

        public static float AngleBetween(Quaternion a, Quaternion b)
        {
            float dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
            return 2f * MathF.Acos(Math.Min(1f, dot));
        }

        /// <summary>Points à <paramref name="distance"/> du code, à l'horizontale, dans 16
        /// directions et à trois hauteurs (0, 1 et 2 m sous et au-dessus du code).</summary>
        public static Vector3[] RingAround(Vector3 center, float distance)
        {
            var points = new Vector3[48];
            for (int i = 0; i < 16; i++)
            {
                float a = i * 2f * MathF.PI / 16f;
                for (int h = 0; h < 3; h++)
                {
                    points[(i * 3) + h] = center + new Vector3(distance * MathF.Cos(a), h - 1f, distance * MathF.Sin(a));
                }
            }

            return points;
        }

        /// <summary>Plus grand écart entre la transformation estimée et la vraie sur des points.</summary>
        public static float MaxError(YawTransform estimate, Vector3[] pointsInJ, out float mean)
        {
            float max = 0f, sum = 0f;
            foreach (Vector3 p in pointsInJ)
            {
                float e = Vector3.Distance(estimate.Apply(p), TrueJToH.Apply(p));
                max = MathF.Max(max, e);
                sum += e;
            }

            mean = sum / pointsInJ.Length;
            return max;
        }
    }
}
