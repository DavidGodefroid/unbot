using System;
using System.Numerics;

namespace Game.AR.Tiers
{
    /// <summary>
    /// Plan vertical détecté (mur, flanc d'armoire), sous une forme neutre, sans type AR
    /// Foundation, dans le repère de la session AR : son contour et sa normale, tournée vers le
    /// côté d'où il a été vu. Sert au niveau C (annexe E, « Niveau C, sans profondeur »).
    /// </summary>
    public readonly struct VerticalPlane
    {
        VerticalPlane(Vector3 normal, Vector3[] boundary)
        {
            Normal = normal;
            Boundary = boundary;
        }

        /// <summary>Normale horizontale unitaire, vers le côté vu par la caméra.</summary>
        public Vector3 Normal { get; }

        /// <summary>Sommets du contour, repère de la session, dans le plan.</summary>
        public Vector3[] Boundary { get; }

        /// <summary>Plan délimité par un polygone simple. Le tableau est gardé tel quel.</summary>
        /// <param name="normal">Normale du plan ; sa composante verticale est ignorée.</param>
        /// <param name="boundary">Au moins trois sommets.</param>
        /// <exception cref="ArgumentException">Moins de trois sommets, ou normale sans composante horizontale.</exception>
        public static VerticalPlane FromBoundary(Vector3 normal, Vector3[] boundary)
        {
            if (boundary == null || boundary.Length < 3)
            {
                throw new ArgumentException("Un contour a au moins trois sommets.", nameof(boundary));
            }

            var flat = new Vector3(normal.X, 0f, normal.Z);
            float length = flat.Length();
            if (!(length > 1e-3f) || float.IsInfinity(length))
            {
                throw new ArgumentException("La normale d'un plan vertical est horizontale.", nameof(normal));
            }

            return new VerticalPlane(flat / length, boundary);
        }

        /// <summary>Rectangle vertical : de <paramref name="a"/> à <paramref name="b"/> au sol
        /// (seuls x et z comptent), entre deux hauteurs.</summary>
        public static VerticalPlane Rectangle(Vector3 a, Vector3 b, float bottom, float top, Vector3 normal)
        {
            return FromBoundary(normal, new[]
            {
                new Vector3(a.X, bottom, a.Z), new Vector3(b.X, bottom, b.Z),
                new Vector3(b.X, top, b.Z), new Vector3(a.X, top, a.Z),
            });
        }
    }
}
