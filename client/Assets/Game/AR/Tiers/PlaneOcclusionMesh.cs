using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.World;

namespace Game.AR.Tiers
{
    /// <summary>
    /// Maillage d'occlusion du niveau C (annexe E, « Niveau C » : « le rendu masque les robots
    /// derrière ces volumes ») : les mêmes volumes que la grille (<see cref="PlaneVoxelizer"/>,
    /// mêmes règles et mêmes réglages), en prismes plutôt qu'en voxels.
    /// <list type="bullet">
    /// <item>Plan vertical : son contour, de la face vue jusqu'à <see cref="PlaneVoxelizer.Thickness"/>
    /// derrière elle.</item>
    /// <item>Plan horizontal assez haut au-dessus du sol (<see cref="PlaneVoxelizer.IsVolume"/>) :
    /// son contour, de sa hauteur jusqu'au sol ; aucun sans sol connu.</item>
    /// </list>
    /// Chaque face de bout est triangulée en éventail depuis le premier sommet : exact pour un
    /// contour convexe (ARCore), un contour concave déborde un peu dans ses creux. Les triangles
    /// n'ont pas de sens imposé : le matériau ne fait aucun tri de faces. Pas de rayon de
    /// conservation : les robots n'existent pas au-delà. Recalculé seulement quand les plans
    /// changent ou quand le niveau C commence ou cesse. Sans Unity.
    /// </summary>
    public sealed class PlaneOcclusionMesh
    {
        readonly PlaneVoxelizer _rules;
        int _version = -1;

        /// <param name="rules">Règles et réglages de la grille du niveau C.</param>
        public PlaneOcclusionMesh(PlaneVoxelizer rules)
        {
            _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        }

        /// <summary>Sommets, repère de la session.</summary>
        public List<Vector3> Vertices { get; } = new List<Vector3>();

        /// <summary>Indices, trois par triangle.</summary>
        public List<int> Triangles { get; } = new List<int>();

        /// <summary>Vrai au niveau C : le maillage doit être dessiné.</summary>
        public bool Active { get; private set; }

        /// <summary>Une image : reconstruit le maillage si le niveau C vient de commencer ou si
        /// la liste des plans a changé, le vide s'il vient de cesser.</summary>
        /// <param name="active">Niveau C.</param>
        /// <param name="planesVersion">Version de la liste des plans (<c>PlaneSource.Version</c>).</param>
        /// <returns>Vrai si le maillage ou <see cref="Active"/> a changé.</returns>
        public bool Update(
            bool active,
            int planesVersion,
            IReadOnlyList<VerticalPlane> vertical,
            IReadOnlyList<HorizontalPlane> horizontal,
            Vector3 camera)
        {
            if (active == Active && (!active || planesVersion == _version))
            {
                return false;
            }

            Active = active;
            _version = active ? planesVersion : -1;
            Vertices.Clear();
            Triangles.Clear();
            if (active)
            {
                Build(vertical, horizontal, camera);
            }

            return true;
        }

        /// <summary>Remplit <see cref="Vertices"/> et <see cref="Triangles"/>, vidés d'abord.</summary>
        /// <returns>Vrai si le sol est connu (les plans horizontaux comptent alors).</returns>
        public bool Build(IReadOnlyList<VerticalPlane> vertical, IReadOnlyList<HorizontalPlane> horizontal, Vector3 camera)
        {
            Vertices.Clear();
            Triangles.Clear();
            for (int n = 0; vertical != null && n < vertical.Count; n++)
            {
                VerticalPlane plane = vertical[n];
                Vector3 depth = -plane.Normal * _rules.Thickness;
                int first = Vertices.Count;
                foreach (Vector3 corner in plane.Boundary)
                {
                    Vertices.Add(corner);
                    Vertices.Add(corner + depth);
                }

                AddPrism(first, plane.Boundary.Length);
            }

            bool known = _rules.TryFloor(horizontal, camera, out float floor);
            for (int n = 0; known && horizontal != null && n < horizontal.Count; n++)
            {
                HorizontalPlane plane = horizontal[n];
                if (!_rules.IsVolume(plane, floor))
                {
                    continue;
                }

                int first = Vertices.Count;
                Vector2[] boundary = plane.Boundary;
                int count = boundary != null ? boundary.Length : 4;
                for (int i = 0; i < count; i++)
                {
                    Vector2 corner = boundary != null ? boundary[i]
                        : new Vector2(i == 1 || i == 2 ? plane.MaxX : plane.MinX, i >= 2 ? plane.MaxZ : plane.MinZ);
                    Vertices.Add(new Vector3(corner.X, plane.Height, corner.Y));
                    Vertices.Add(new Vector3(corner.X, floor, corner.Y));
                }

                AddPrism(first, count);
            }

            return known;
        }

        /// <summary>Prisme dont les sommets vont par paires (dessus, dessous) à partir de
        /// <paramref name="first"/> : deux faces de bout en éventail et un quadrilatère par côté.</summary>
        void AddPrism(int first, int count)
        {
            for (int i = 1; i + 1 < count; i++)
            {
                AddTriangle(first, first + (2 * i), first + (2 * (i + 1)));
                AddTriangle(first + 1, first + (2 * (i + 1)) + 1, first + (2 * i) + 1);
            }

            for (int i = 0; i < count; i++)
            {
                int a = first + (2 * i);
                int b = first + (2 * ((i + 1) % count));
                AddTriangle(a, b, b + 1);
                AddTriangle(a, b + 1, a + 1);
            }
        }

        void AddTriangle(int a, int b, int c)
        {
            Triangles.Add(a);
            Triangles.Add(b);
            Triangles.Add(c);
        }
    }
}
