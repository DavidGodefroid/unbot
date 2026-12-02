using System;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Ouverture de la caméra : champ vertical et rapport largeur sur hauteur de l'écran.</summary>
    public readonly struct ViewFrustum
    {
        public ViewFrustum(float verticalFovDegrees, float aspect)
        {
            VerticalFovDegrees = verticalFovDegrees;
            Aspect = aspect;
        }

        public float VerticalFovDegrees { get; }

        /// <summary>Largeur divisée par hauteur : inférieur à 1 en portrait.</summary>
        public float Aspect { get; }

        /// <summary>Tangente du demi-champ vertical.</summary>
        public float TanHalfVertical => MathF.Tan(Math.Clamp(VerticalFovDegrees, 1f, 179f) * MathF.PI / 360f);

        /// <summary>Tangente du demi-champ horizontal.</summary>
        public float TanHalfHorizontal => TanHalfVertical * MathF.Max(Aspect, 1e-3f);
    }

    /// <summary>Flèche posée au bord de l'écran, vers un point hors champ.</summary>
    public readonly struct EdgeArrow
    {
        public EdgeArrow(Vector2 position, Vector2 direction)
        {
            Position = position;
            Direction = direction;
        }

        /// <summary>Position en coordonnées d'écran normalisées : x et y de −1 à 1, x vers la
        /// droite, y vers le haut, (0, 0) au centre.</summary>
        public Vector2 Position { get; }

        /// <summary>Direction de la flèche à l'écran, de longueur 1 : x vers la droite, y vers le
        /// haut, en proportions réelles de l'écran (pas en coordonnées normalisées).</summary>
        public Vector2 Direction { get; }

        /// <summary>Angle de la flèche, en degrés, sens trigonométrique : 0 vers la droite, 90 vers le haut.</summary>
        public float AngleDegrees => MathF.Atan2(Direction.Y, Direction.X) * 180f / MathF.PI;
    }

    /// <summary>
    /// Projection d'un point du monde sur l'écran, à partir de la pose de la caméra (axes de
    /// Unity : +Z devant, +X à droite, +Y en haut) et de son ouverture. Fonctions pures : la
    /// position et la pose sont dans le même repère, quel qu'il soit.
    /// </summary>
    public static class ScreenProjection
    {
        /// <summary>Direction de <see cref="ArrowTo"/> pour une cible exactement dans l'axe de la
        /// caméra (devant, derrière, ou sur la caméra) : aucun côté n'est plus court. Convention :
        /// la flèche pointe vers le haut de l'écran (« relever le téléphone, se retourner »). Seule
        /// la flèche rouge s'en sert ; <see cref="TryArrowTo"/> n'en rend pas.</summary>
        public static readonly Vector2 OnAxisDirection = new Vector2(0f, 1f);

        private const float AxisEpsilon = 1e-5f;

        /// <summary>Le point dans le repère de la caméra : x à droite, y en haut, z devant.</summary>
        public static Vector3 ToCameraSpace(Vector3 cameraPosition, Quaternion cameraRotation, Vector3 point)
        {
            return Vector3.Transform(point - cameraPosition, Quaternion.Conjugate(cameraRotation));
        }

        /// <summary>Projette le point. Rend vrai s'il est devant la caméra et dans le cadre ;
        /// <paramref name="screen"/> est alors sa position normalisée (−1 à 1).</summary>
        public static bool TryProject(Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum, Vector3 point, out Vector2 screen)
        {
            Vector3 local = ToCameraSpace(cameraPosition, cameraRotation, point);
            if (local.Z <= AxisEpsilon)
            {
                screen = default;
                return false;
            }

            screen = new Vector2(local.X / (local.Z * frustum.TanHalfHorizontal), local.Y / (local.Z * frustum.TanHalfVertical));
            return MathF.Abs(screen.X) <= 1f && MathF.Abs(screen.Y) <= 1f;
        }

        /// <summary>
        /// Flèche de bord d'écran vers le point : sa direction est celle du plus court mouvement du
        /// téléphone qui ramène le point vers le centre (pour un point derrière, le côté où il se
        /// trouve), sa position l'intersection de cette direction avec le cadre réduit de
        /// <paramref name="margin"/>. Rend faux, sans flèche, si le point est dans l'axe de la
        /// caméra ou sur elle : il n'y a alors aucune direction à montrer.
        /// </summary>
        public static bool TryArrowTo(Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum, Vector3 point, float margin, out EdgeArrow arrow)
        {
            Vector3 local = ToCameraSpace(cameraPosition, cameraRotation, point);
            var planar = new Vector2(local.X, local.Y);
            float length = planar.Length();
            if (!(length > AxisEpsilon * MathF.Max(1f, MathF.Abs(local.Z))))
            {
                arrow = default;
                return false;
            }

            arrow = Place(frustum, planar / length, margin);
            return true;
        }

        /// <summary>Comme <see cref="TryArrowTo"/>, mais toujours une flèche : dans l'axe, elle pointe
        /// vers <see cref="OnAxisDirection"/>.</summary>
        public static EdgeArrow ArrowTo(Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum, Vector3 point, float margin)
        {
            return TryArrowTo(cameraPosition, cameraRotation, frustum, point, margin, out EdgeArrow arrow)
                ? arrow
                : Place(frustum, OnAxisDirection, margin);
        }

        private static EdgeArrow Place(ViewFrustum frustum, Vector2 direction, float margin)
        {
            // Même direction en coordonnées normalisées, puis mise à l'échelle jusqu'au cadre.
            var normalized = new Vector2(direction.X / MathF.Max(frustum.Aspect, 1e-3f), direction.Y);
            float limit = Math.Clamp(1f - margin, 0.1f, 1f);
            float reach = MathF.Max(MathF.Abs(normalized.X), MathF.Abs(normalized.Y));
            return new EdgeArrow(normalized * (limit / reach), direction);
        }
    }
}
