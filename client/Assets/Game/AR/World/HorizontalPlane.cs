using System;
using System.Numerics;

namespace Game.AR.World
{
    /// <summary>
    /// Plan horizontal détecté, sous une forme neutre, sans type AR Foundation, dans le repère
    /// de la session AR. Le contour est une liste de sommets (x, z) ; sans contour, l'emprise
    /// est la boîte englobante.
    /// </summary>
    public readonly struct HorizontalPlane
    {
        HorizontalPlane(float height, float area, float minX, float minZ, float maxX, float maxZ, Vector2[] boundary)
        {
            Height = height;
            Area = area;
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
            Boundary = boundary;
        }

        /// <summary>Hauteur du plan, en mètres, repère de la session.</summary>
        public float Height { get; }

        /// <summary>Aire de l'emprise, en m².</summary>
        public float Area { get; }

        public float MinX { get; }

        public float MinZ { get; }

        public float MaxX { get; }

        public float MaxZ { get; }

        /// <summary>Sommets (x, z) du contour, ou <c>null</c> pour un rectangle.</summary>
        public Vector2[] Boundary { get; }

        /// <summary>Plan rectangulaire aligné sur les axes.</summary>
        public static HorizontalPlane FromBounds(float height, float minX, float minZ, float maxX, float maxZ)
        {
            float area = MathF.Max(0f, maxX - minX) * MathF.Max(0f, maxZ - minZ);
            return new HorizontalPlane(height, area, minX, minZ, maxX, maxZ, null);
        }

        /// <summary>Plan délimité par un polygone simple, dans un sens ou dans l'autre. Le
        /// tableau est gardé tel quel : l'appelant ne le modifie plus.</summary>
        /// <exception cref="ArgumentException">Moins de trois sommets.</exception>
        public static HorizontalPlane FromBoundary(float height, Vector2[] boundary)
        {
            if (boundary == null || boundary.Length < 3)
            {
                throw new ArgumentException("Un contour a au moins trois sommets.", nameof(boundary));
            }

            Vector2 min = boundary[0];
            Vector2 max = boundary[0];
            float twiceArea = 0f;
            for (int n = 0; n < boundary.Length; n++)
            {
                Vector2 a = boundary[n];
                Vector2 b = boundary[(n + 1) % boundary.Length];
                min = Vector2.Min(min, a);
                max = Vector2.Max(max, a);
                twiceArea += (a.X * b.Y) - (b.X * a.Y);
            }

            return new HorizontalPlane(height, MathF.Abs(twiceArea) / 2f, min.X, min.Y, max.X, max.Y, boundary);
        }

        /// <summary>Vrai si le point (x, z) est dans l'emprise. Un point posé sur le bord d'un
        /// contour peut tomber d'un côté ou de l'autre.</summary>
        public bool Contains(float x, float z)
        {
            if (!(x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ))
            {
                return false;
            }

            if (Boundary == null)
            {
                return true;
            }

            // Règle pair-impair : nombre d'arêtes coupées par la demi-droite vers +X.
            bool inside = false;
            for (int n = 0, last = Boundary.Length - 1; n < Boundary.Length; last = n++)
            {
                Vector2 a = Boundary[n];
                Vector2 b = Boundary[last];
                if ((a.Y > z) != (b.Y > z) && x < a.X + ((z - a.Y) * (b.X - a.X) / (b.Y - a.Y)))
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        /// <summary>Vrai si le rectangle est entièrement dans l'emprise : ses quatre coins y
        /// sont. Exact pour un contour convexe.</summary>
        public bool ContainsRectangle(float minX, float minZ, float maxX, float maxZ)
        {
            return Contains(minX, minZ) && Contains(maxX, minZ) && Contains(minX, maxZ) && Contains(maxX, maxZ);
        }
    }
}
