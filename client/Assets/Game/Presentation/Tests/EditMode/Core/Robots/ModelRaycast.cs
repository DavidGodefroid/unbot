using System;
using System.Numerics;

namespace Game.Presentation.Tests
{
    /// <summary>Lancer de rayon sur les triangles d'un modèle, pour les tests de visibilité.</summary>
    internal static class ModelRaycast
    {
        /// <summary>Premier volume touché par le segment <paramref name="from"/> → <paramref name="to"/>
        /// (Möller–Trumbore, faces des deux côtés), ou <c>null</c>.</summary>
        public static ModelPart? FirstHit(RobotModel model, Vector3 from, Vector3 to)
        {
            Vector3 direction = to - from;
            float best = float.PositiveInfinity;
            ModelPart? hit = null;
            foreach (ModelPart part in model.Parts)
            {
                ModelSegment segment = model.Segments[part.Segment];
                for (int v = part.FirstVertex; v < part.FirstVertex + part.VertexCount; v += 3)
                {
                    Vector3 a = segment.Mesh.Positions[v] + segment.Pivot;
                    Vector3 b = segment.Mesh.Positions[v + 1] + segment.Pivot;
                    Vector3 c = segment.Mesh.Positions[v + 2] + segment.Pivot;
                    float t = Intersect(from, direction, a, b, c);
                    if (t < best)
                    {
                        best = t;
                        hit = part;
                    }
                }
            }

            return hit;
        }

        /// <summary>Fraction de <paramref name="direction"/> où le rayon coupe le triangle, ou l'infini.</summary>
        public static float Intersect(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(direction, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-12f)
            {
                return float.PositiveInfinity;
            }

            Vector3 s = origin - a;
            float u = Vector3.Dot(s, p) / det;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(direction, q) / det;
            float t = Vector3.Dot(e2, q) / det;
            return u < 0f || v < 0f || u + v > 1f || t < 0f || t > 1f ? float.PositiveInfinity : t;
        }
    }
}
