using System;
using System.Numerics;

namespace Game.Core.Combat
{
    /// <summary>Intersections d'un rayon (direction unitaire) avec les volumes de touche des robots.</summary>
    internal static class RayIntersection
    {
        private const float Epsilon = 1e-6f;

        /// <summary>
        /// Distance d'entrée dans le cylindre vertical fermé posé sur <paramref name="baseCenter"/> ;
        /// 0 si l'origine est dedans.
        /// </summary>
        internal static bool Cylinder(
            Vector3 origin, Vector3 dir, Vector3 baseCenter, float radius, float height, out float distance)
        {
            distance = 0f;
            Vector3 o = origin - baseCenter;
            float enter = 0f;
            float exit = float.MaxValue;

            // Cercle dans le plan horizontal.
            float a = (dir.X * dir.X) + (dir.Z * dir.Z);
            float c = (o.X * o.X) + (o.Z * o.Z) - (radius * radius);
            if (a < Epsilon)
            {
                if (c > 0f)
                {
                    return false;
                }
            }
            else
            {
                float b = (o.X * dir.X) + (o.Z * dir.Z);
                float disc = (b * b) - (a * c);
                if (disc < 0f)
                {
                    return false;
                }

                float root = MathF.Sqrt(disc);
                enter = MathF.Max(enter, (-b - root) / a);
                exit = MathF.Min(exit, (-b + root) / a);
            }

            // Tranche entre la base et le sommet.
            if (MathF.Abs(dir.Y) < Epsilon)
            {
                if (o.Y < 0f || o.Y > height)
                {
                    return false;
                }
            }
            else
            {
                float t0 = -o.Y / dir.Y;
                float t1 = (height - o.Y) / dir.Y;
                enter = MathF.Max(enter, MathF.Min(t0, t1));
                exit = MathF.Min(exit, MathF.Max(t0, t1));
            }

            distance = enter;
            return enter <= exit;
        }

        /// <summary>Distance d'entrée dans la sphère ; 0 si l'origine est dedans.</summary>
        internal static bool Sphere(Vector3 origin, Vector3 dir, Vector3 center, float radius, out float distance)
        {
            distance = 0f;
            Vector3 o = origin - center;
            float b = Vector3.Dot(o, dir);
            float disc = (b * b) - (Vector3.Dot(o, o) - (radius * radius));
            if (disc < 0f)
            {
                return false;
            }

            float root = MathF.Sqrt(disc);
            if (-b + root < 0f)
            {
                return false;
            }

            distance = MathF.Max(0f, -b - root);
            return true;
        }
    }
}
