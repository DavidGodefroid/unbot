using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;

namespace Game.AR.Tiers
{
    /// <summary>
    /// Géométrie du niveau C, sans profondeur (spec, section 4 ; annexe E, « Niveau C ») : les
    /// plans détectés deviennent des voxels pleins, que la grille d'occupation rend ensuite aux
    /// mêmes requêtes que pour les niveaux A et B (lignes de vue, tirs, navigation).
    /// <list type="bullet">
    /// <item>Chaque plan vertical devient plein sur toute sa surface, sur <see cref="Thickness"/>
    /// derrière sa face vue.</item>
    /// <item>Chaque plan horizontal tourné vers le haut situé à plus de
    /// <see cref="MinHeightAboveFloor"/> du sol (table, lit) devient un volume plein jusqu'au sol.
    /// Le sol est celui de <see cref="FloorEstimate.TryFromPlanes"/> ; sans sol connu, seuls les
    /// plans verticaux comptent.</item>
    /// <item>Rien au-delà du rayon de conservation de la grille autour de la caméra (annexe E, étape 8).</item>
    /// </list>
    /// Conséquence voulue : un passant, un objet bas ou petit, que la détection de plans ne voit
    /// pas, ne couvre ni le joueur ni les robots. Sans Unity ; un seul thread à la fois.
    /// </summary>
    public sealed class PlaneVoxelizer
    {
        /// <summary>Enfoncement de la première couche derrière la face, comme <c>HitInset</c> : un
        /// mur posé sur une limite de voxel remplit le voxel du mur, pas celui de devant.</summary>
        const float Inset = 0.02f;

        readonly float _voxel;
        readonly float _keepRadius;
        readonly FloorEstimate _floor;

        /// <param name="occupancy">Réglages de la grille (taille de voxel, rayon) ; <c>null</c> pour l'annexe E.</param>
        /// <param name="world">Réglages du sol ; <c>null</c> pour l'annexe E.</param>
        public PlaneVoxelizer(OccupancySettings occupancy = null, WorldSettings world = null)
        {
            OccupancySettings settings = (occupancy ?? new OccupancySettings()).ValidatedCopy();
            _voxel = settings.VoxelSize;
            _keepRadius = settings.KeepRadius;
            _floor = new FloorEstimate(world);
        }

        /// <summary>Épaisseur donnée à un plan vertical, en mètres (annexe E : 10 cm).</summary>
        public float Thickness { get; set; } = 0.1f;

        /// <summary>Un plan horizontal plus haut que cela au-dessus du sol devient un volume
        /// plein jusqu'au sol, en mètres (annexe E : 0,3 m).</summary>
        public float MinHeightAboveFloor { get; set; } = 0.3f;

        /// <summary>Remplit <paramref name="points"/> (vidée d'abord) d'un point par voxel plein
        /// au moins, repère de la session, à passer à <see cref="OccupancyGrid.ReplaceAll"/>.</summary>
        /// <param name="vertical">Plans verticaux ; peut être <c>null</c>.</param>
        /// <param name="horizontal">Plans horizontaux tournés vers le haut, sol compris ; peut être <c>null</c>.</param>
        /// <param name="camera">Position de la caméra, repère de la session.</param>
        /// <param name="points">Sortie.</param>
        /// <param name="floor">Hauteur du sol retenue, si connue.</param>
        /// <returns>Vrai si le sol est connu (les plans horizontaux ont alors été extrudés).</returns>
        public bool Voxelize(
            IReadOnlyList<VerticalPlane> vertical,
            IReadOnlyList<HorizontalPlane> horizontal,
            Vector3 camera,
            List<Vector3> points,
            out float floor)
        {
            if (points == null)
            {
                throw new ArgumentNullException(nameof(points));
            }

            if (!(Thickness > 2f * Inset) || !(MinHeightAboveFloor >= 0f) || float.IsInfinity(Thickness + MinHeightAboveFloor))
            {
                throw new InvalidOperationException("Épaisseur ou hauteur minimale hors domaine.");
            }

            points.Clear();
            for (int n = 0; vertical != null && n < vertical.Count; n++)
            {
                AddVertical(vertical[n], camera, points);
            }

            bool known = _floor.TryFromPlanes(horizontal, camera.Y, out floor);
            for (int n = 0; known && horizontal != null && n < horizontal.Count; n++)
            {
                if (horizontal[n].Height - floor > MinHeightAboveFloor)
                {
                    AddColumn(horizontal[n], floor, camera, points);
                }
            }

            return known;
        }

        void AddVertical(VerticalPlane plane, Vector3 camera, List<Vector3> points)
        {
            Vector3[] boundary = plane.Boundary;
            Vector3 normal = plane.Normal;
            var along = new Vector3(-normal.Z, 0f, normal.X);
            Vector3 origin = boundary[0];
            var corners = new Vector2[boundary.Length];
            Vector2 min = new Vector2(float.MaxValue);
            Vector2 max = new Vector2(float.MinValue);
            for (int n = 0; n < boundary.Length; n++)
            {
                corners[n] = new Vector2(Vector3.Dot(boundary[n] - origin, along), boundary[n].Y);
                min = Vector2.Min(min, corners[n]);
                max = Vector2.Max(max, corners[n]);
            }

            float step = 0.5f * _voxel;
            float[] depths = { Inset, 0.5f * Thickness, Thickness - Inset };
            for (float t = min.Y + (0.5f * step); t < max.Y; t += step)
            {
                for (float s = min.X + (0.5f * step); s < max.X; s += step)
                {
                    if (!Inside(corners, s, t))
                    {
                        continue;
                    }

                    var face = new Vector3(origin.X + (along.X * s), t, origin.Z + (along.Z * s));
                    foreach (float depth in depths)
                    {
                        Add(face - (normal * depth), camera, points);
                    }
                }
            }
        }

        void AddColumn(HorizontalPlane plane, float floor, Vector3 camera, List<Vector3> points)
        {
            int bottom = (int)MathF.Floor(floor / _voxel);
            int top = (int)MathF.Ceiling(plane.Height / _voxel) - 1;
            float step = 0.5f * _voxel;
            for (float z = plane.MinZ + (0.5f * step); z < plane.MaxZ; z += step)
            {
                for (float x = plane.MinX + (0.5f * step); x < plane.MaxX; x += step)
                {
                    if (!plane.Contains(x, z))
                    {
                        continue;
                    }

                    // Couches de voxels qui mordent sur ]sol ; hauteur du plan[.
                    for (int layer = bottom; layer <= top; layer++)
                    {
                        if ((layer + 1) * _voxel > floor && layer * _voxel < plane.Height)
                        {
                            Add(new Vector3(x, (layer + 0.5f) * _voxel, z), camera, points);
                        }
                    }
                }
            }
        }

        void Add(Vector3 point, Vector3 camera, List<Vector3> points)
        {
            if (Vector3.DistanceSquared(point, camera) <= _keepRadius * _keepRadius)
            {
                points.Add(point);
            }
        }

        /// <summary>Règle pair-impair dans le repère du plan.</summary>
        static bool Inside(Vector2[] polygon, float x, float y)
        {
            bool inside = false;
            for (int n = 0, last = polygon.Length - 1; n < polygon.Length; last = n++)
            {
                Vector2 a = polygon[n];
                Vector2 b = polygon[last];
                if ((a.Y > y) != (b.Y > y) && x < a.X + ((y - a.Y) * (b.X - a.X) / (b.Y - a.Y)))
                {
                    inside = !inside;
                }
            }

            return inside;
        }
    }
}
