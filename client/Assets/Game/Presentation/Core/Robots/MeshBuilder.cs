using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Surface d'un maillage généré : un sous-maillage, donc un matériau.</summary>
    public enum Surface
    {
        /// <summary>Métal sombre.</summary>
        Metal = 0,

        /// <summary>Blindage, métal un peu plus clair pour détacher les volumes.</summary>
        Plate = 1,

        /// <summary>Lumière émissive orange des yeux.</summary>
        Glow = 2,

        /// <summary>Lumière émissive orange du point faible, à part : un impact ne fait briller qu'elle.</summary>
        Weak = 3,
    }

    /// <summary>
    /// Maillage généré par code, sans <c>UnityEngine</c> : sommets, normales plates (un jeu de
    /// sommets par face) et triangles rangés par <see cref="Surface"/>. Seulement des volumes
    /// convexes simples : pavé, prisme (éventuellement effilé) et gemme (octaèdre).
    /// </summary>
    /// <remarks>
    /// Repère du jeu, identique à celui de Unity (y vers le haut, z devant). Chaque triangle
    /// <c>(a, b, c)</c> a sa normale <c>(b − a) × (c − a)</c> tournée vers l'extérieur du volume :
    /// c'est l'ordre horaire vu de l'extérieur, celui des faces avant de Unity. Les tests le vérifient
    /// pour chaque triangle.
    /// </remarks>
    public sealed class MeshBuilder
    {
        /// <summary>Nombre de valeurs de <see cref="Surface"/>.</summary>
        public const int SurfaceCount = 4;

        private readonly List<Vector3> _positions = new List<Vector3>();
        private readonly List<Vector3> _normals = new List<Vector3>();
        private readonly List<int>[] _triangles = { new List<int>(), new List<int>(), new List<int>(), new List<int>() };
        private readonly Vector3[] _ring = new Vector3[2 * MaxSides];

        /// <summary>Côtés d'un prisme au plus.</summary>
        public const int MaxSides = 32;

        public IReadOnlyList<Vector3> Positions => _positions;

        /// <summary>Normale de chaque sommet, unitaire : celle de sa face.</summary>
        public IReadOnlyList<Vector3> Normals => _normals;

        public int VertexCount => _positions.Count;

        public int TriangleCount => (_triangles[0].Count + _triangles[1].Count + _triangles[2].Count + _triangles[3].Count) / 3;

        /// <summary>Indices des triangles d'une surface, trois par triangle.</summary>
        public IReadOnlyList<int> Triangles(Surface surface) => _triangles[(int)surface];

        /// <summary>Pavé de dimensions <paramref name="size"/>, centré, tourné : 12 triangles.</summary>
        public void AddBox(Vector3 center, Vector3 size, Quaternion rotation, Surface surface)
        {
            if (!(size.X > 0f && size.Y > 0f && size.Z > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(size), size, "Dimensions strictement positives attendues.");
            }

            Vector3 h = size / 2f;
            for (int i = 0; i < 8; i++)
            {
                var local = new Vector3((i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z);
                _ring[i] = center + Vector3.Transform(local, rotation);
            }

            // Faces −x, +x, −y, +y, −z, +z : coins dans l'ordre du pourtour, sens corrigé par AddFace.
            AddQuad(0, 2, 6, 4, center, surface);
            AddQuad(1, 3, 7, 5, center, surface);
            AddQuad(0, 1, 5, 4, center, surface);
            AddQuad(2, 3, 7, 6, center, surface);
            AddQuad(0, 1, 3, 2, center, surface);
            AddQuad(4, 5, 7, 6, center, surface);
        }

        /// <summary>
        /// Prisme droit à <paramref name="sides"/> côtés d'axe y local, centré, rayon
        /// <paramref name="bottomRadius"/> en bas et <paramref name="topRadius"/> en haut (tronc de
        /// pyramide s'ils diffèrent) : <c>4 × côtés − 4</c> triangles.
        /// </summary>
        public void AddPrism(Vector3 center, float bottomRadius, float topRadius, float length, int sides, Quaternion rotation, Surface surface)
        {
            if (sides < 3 || sides > MaxSides)
            {
                throw new ArgumentOutOfRangeException(nameof(sides), sides, $"De 3 à {MaxSides} côtés.");
            }

            if (!(bottomRadius > 0f && topRadius > 0f && length > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(length), "Rayons et longueur strictement positifs attendus.");
            }

            for (int i = 0; i < sides; i++)
            {
                // Demi-pas de décalage : une face, et non une arête, regarde vers +z local.
                float angle = (2f * MathF.PI * (i + 0.5f) / sides) - (MathF.PI / 2f);
                var direction = new Vector3(MathF.Cos(angle), 0f, -MathF.Sin(angle));
                _ring[i] = center + Vector3.Transform((direction * bottomRadius) - new Vector3(0f, length / 2f, 0f), rotation);
                _ring[sides + i] = center + Vector3.Transform((direction * topRadius) + new Vector3(0f, length / 2f, 0f), rotation);
            }

            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                AddQuad(i, next, sides + next, sides + i, center, surface);
            }

            for (int i = 1; i < sides - 1; i++)
            {
                AddFace(_ring[0], _ring[i], _ring[i + 1], center, surface);
                AddFace(_ring[sides], _ring[sides + i], _ring[sides + i + 1], center, surface);
            }
        }

        /// <summary>Gemme : octaèdre régulier de rayon <paramref name="radius"/>, 8 triangles.</summary>
        public void AddGem(Vector3 center, float radius, Surface surface)
        {
            if (!(radius > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(radius), radius, "Rayon strictement positif attendu.");
            }

            for (int i = 0; i < 8; i++)
            {
                var x = new Vector3((i & 1) == 0 ? -radius : radius, 0f, 0f);
                var y = new Vector3(0f, (i & 2) == 0 ? -radius : radius, 0f);
                var z = new Vector3(0f, 0f, (i & 4) == 0 ? -radius : radius);
                AddFace(center + x, center + y, center + z, center, surface);
            }
        }

        /// <summary>Boîte englobante des sommets ajoutés depuis <paramref name="firstVertex"/>.</summary>
        public (Vector3 Min, Vector3 Max) Bounds(int firstVertex = 0)
        {
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            for (int i = firstVertex; i < _positions.Count; i++)
            {
                min = Vector3.Min(min, _positions[i]);
                max = Vector3.Max(max, _positions[i]);
            }

            return (min, max);
        }

        private void AddQuad(int a, int b, int c, int d, Vector3 inside, Surface surface)
        {
            AddFace(_ring[a], _ring[b], _ring[c], inside, surface);
            AddFace(_ring[a], _ring[c], _ring[d], inside, surface);
        }

        /// <summary>Un triangle d'un volume convexe, retourné si besoin pour que sa normale s'éloigne
        /// de <paramref name="inside"/>, un point intérieur du volume.</summary>
        private void AddFace(Vector3 a, Vector3 b, Vector3 c, Vector3 inside, Surface surface)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(normal, ((a + b + c) / 3f) - inside) < 0f)
            {
                (b, c) = (c, b);
                normal = -normal;
            }

            normal = Vector3.Normalize(normal);
            List<int> triangles = _triangles[(int)surface];
            triangles.Add(_positions.Count);
            triangles.Add(_positions.Count + 1);
            triangles.Add(_positions.Count + 2);
            _positions.Add(a);
            _positions.Add(b);
            _positions.Add(c);
            _normals.Add(normal);
            _normals.Add(normal);
            _normals.Add(normal);
        }
    }
}
