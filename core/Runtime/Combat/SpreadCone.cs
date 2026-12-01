using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Combat
{
    /// <summary>Tirage de la direction d'un tir dans le cône de dispersion de l'arme.</summary>
    public static class SpreadCone
    {
        /// <summary>
        /// Direction unitaire tirée uniformément (en angle solide) dans le cône d'axe
        /// <paramref name="forward"/>. <paramref name="spreadDegrees"/> est l'écart maximal à l'axe
        /// (demi-angle du cône). Consomme toujours deux valeurs de <paramref name="random"/>,
        /// pour que la suite des tirages ne dépende pas de l'arme.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="forward"/> nul, infini ou NaN.</exception>
        public static Vector3 Sample(Vector3 forward, float spreadDegrees, IRandom random)
        {
            if (random == null)
            {
                throw new ArgumentNullException(nameof(random));
            }

            float length = forward.Length();
            if (!(length > 0f) || float.IsInfinity(length))
            {
                throw new ArgumentException("L'axe de visée doit être fini et non nul.", nameof(forward));
            }

            Vector3 axis = forward / length;
            float u = random.NextFloat();
            float v = random.NextFloat();
            if (spreadDegrees <= 0f)
            {
                return axis;
            }

            float cosMax = MathF.Cos(spreadDegrees * (MathF.PI / 180f));
            float cos = 1f - (u * (1f - cosMax));
            float sin = MathF.Sqrt(MathF.Max(0f, 1f - (cos * cos)));
            float phi = 2f * MathF.PI * v;

            Vector3 helper = MathF.Abs(axis.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 right = Vector3.Normalize(Vector3.Cross(helper, axis));
            Vector3 up = Vector3.Cross(axis, right);
            Vector3 direction = (axis * cos) + (right * (sin * MathF.Cos(phi))) + (up * (sin * MathF.Sin(phi)));
            return Vector3.Normalize(direction);
        }
    }
}
