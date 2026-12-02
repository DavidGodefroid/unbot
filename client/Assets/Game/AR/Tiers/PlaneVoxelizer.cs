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
    /// derrière sa face vue : la dalle [<c>Inset</c> ; <see cref="Thickness"/> − <c>Inset</c>]
    /// derrière la face.</item>
    /// <item>Chaque plan horizontal tourné vers le haut situé à plus de
    /// <see cref="MinHeightAboveFloor"/> du sol (table, lit) devient un volume plein jusqu'au sol.
    /// Le sol est celui de <see cref="FloorEstimate.TryFromPlanes"/> ; sans sol connu, seuls les
    /// plans verticaux comptent.</item>
    /// <item>Rien au-delà du rayon de conservation de la grille autour de la caméra (annexe E, étape 8).</item>
    /// </list>
    /// <para>Coût : les indices de voxels sont parcourus directement, colonne par colonne, et
    /// chaque voxel plein donne un seul point, son centre. <see cref="Visited"/> compte les
    /// colonnes et voxels examinés. Aucune allocation, hors croissance de la liste de sortie.</para>
    /// <para>Contours : la hauteur d'une colonne de mur est l'enveloppe du contour sur la largeur
    /// de la colonne ; une colonne de table est pleine si son centre est dans le contour. Exact
    /// pour un contour convexe ; un contour concave est rempli jusqu'à son enveloppe verticale.</para>
    /// Conséquence voulue : un passant, un objet bas ou petit, que la détection de plans ne voit
    /// pas, ne couvre ni le joueur ni les robots. Sans Unity ; un seul thread à la fois.
    /// </summary>
    public sealed class PlaneVoxelizer
    {
        /// <summary>Enfoncement de la dalle derrière la face, comme <c>HitInset</c> : un mur posé
        /// sur une limite de voxel remplit le voxel du mur, pas celui de devant.</summary>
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

        /// <summary>Colonnes et voxels examinés depuis le dernier <see cref="Voxelize"/> ou
        /// <see cref="ResetVisited"/> : mesure du coût, indépendante de la machine.</summary>
        public long Visited { get; private set; }

        public void ResetVisited() => Visited = 0;

        /// <summary>Remplit <paramref name="points"/> (vidée d'abord) du centre de chaque voxel
        /// plein, une fois par plan qui le remplit, repère de la session, à passer à
        /// <see cref="OccupancyGrid.ReplaceAll"/>.</summary>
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

            Validate();
            points.Clear();
            Visited = 0;
            for (int n = 0; vertical != null && n < vertical.Count; n++)
            {
                AddWall(vertical[n], camera, points);
            }

            bool known = TryFloor(horizontal, camera, out floor);
            for (int n = 0; known && horizontal != null && n < horizontal.Count; n++)
            {
                if (IsVolume(horizontal[n], floor))
                {
                    AddColumn(horizontal[n], floor, camera, points);
                }
            }

            return known;
        }

        /// <summary>Sol retenu parmi les plans horizontaux, sous la caméra.</summary>
        public bool TryFloor(IReadOnlyList<HorizontalPlane> horizontal, Vector3 camera, out float floor)
        {
            return _floor.TryFromPlanes(horizontal, camera.Y, out floor);
        }

        /// <summary>Vrai si ce plan horizontal devient un volume plein jusqu'au sol.</summary>
        public bool IsVolume(in HorizontalPlane plane, float floor) => plane.Height - floor > MinHeightAboveFloor;

        /// <summary>Couche de voxels du sol : les volumes posés au sol n'en dépendent que par elle.</summary>
        public int FloorLayer(float floor) => (int)MathF.Floor(floor / _voxel);

        /// <summary>Ajoute le centre de chaque voxel de la dalle d'un plan vertical.</summary>
        public void AddWall(in VerticalPlane plane, Vector3 camera, List<Vector3> points) => AddWall(plane, camera, points, null);

        /// <summary>Même chose, indices des voxels au lieu de leurs centres (<see cref="PlaneVolumes"/>).</summary>
        internal void AddWall(in VerticalPlane plane, Vector3 camera, List<VoxelIndex> voxels) => AddWall(plane, camera, null, voxels);

        void AddWall(in VerticalPlane plane, Vector3 camera, List<Vector3> points, List<VoxelIndex> voxels)
        {
            Validate();
            Vector3[] boundary = plane.Boundary;
            Vector3 normal = plane.Normal;
            var along = new Vector2(-normal.Z, normal.X);
            var back = new Vector2(-normal.X, -normal.Z);
            var origin = new Vector2(boundary[0].X, boundary[0].Z);
            float sMin = float.MaxValue, sMax = float.MinValue;
            for (int n = 0; n < boundary.Length; n++)
            {
                float s = Vector2.Dot(new Vector2(boundary[n].X, boundary[n].Z) - origin, along);
                sMin = MathF.Min(sMin, s);
                sMax = MathF.Max(sMax, s);
            }

            // Coins de la dalle, vue de dessus : face enfoncée de Inset, dos à Thickness - Inset.
            float d0 = Inset, d1 = Thickness - Inset;
            Vector2 c00 = origin + (along * sMin) + (back * d0), c10 = origin + (along * sMax) + (back * d0);
            Vector2 c11 = origin + (along * sMax) + (back * d1), c01 = origin + (along * sMin) + (back * d1);
            Vector2 low = Vector2.Min(Vector2.Min(c00, c10), Vector2.Min(c11, c01));
            Vector2 high = Vector2.Max(Vector2.Max(c00, c10), Vector2.Max(c11, c01));
            for (int ix = First(low.X); ix <= Last(high.X); ix++)
            {
                float x0 = ix * _voxel, x1 = x0 + _voxel;
                float zLow = float.MaxValue, zHigh = float.MinValue;
                Clip(c00.X, c00.Y, c10.X, c10.Y, x0, x1, ref zLow, ref zHigh);
                Clip(c10.X, c10.Y, c11.X, c11.Y, x0, x1, ref zLow, ref zHigh);
                Clip(c11.X, c11.Y, c01.X, c01.Y, x0, x1, ref zLow, ref zHigh);
                Clip(c01.X, c01.Y, c00.X, c00.Y, x0, x1, ref zLow, ref zHigh);
                if (!(zLow <= zHigh))
                {
                    continue;
                }

                for (int iz = First(zLow); iz <= Last(zHigh); iz++)
                {
                    Visited++;
                    float z0 = iz * _voxel, z1 = z0 + _voxel;
                    float a = Vector2.Dot(new Vector2(x0, z0) - origin, along), b = Vector2.Dot(new Vector2(x1, z0) - origin, along);
                    float c = Vector2.Dot(new Vector2(x0, z1) - origin, along), d = Vector2.Dot(new Vector2(x1, z1) - origin, along);
                    float from = MathF.Max(sMin, MathF.Min(MathF.Min(a, b), MathF.Min(c, d)));
                    float to = MathF.Min(sMax, MathF.Max(MathF.Max(a, b), MathF.Max(c, d)));
                    float tLow = float.MaxValue, tHigh = float.MinValue;
                    for (int n = 0, last = boundary.Length - 1; n < boundary.Length; last = n++)
                    {
                        Vector3 p = boundary[last], q = boundary[n];
                        float sp = Vector2.Dot(new Vector2(p.X, p.Z) - origin, along);
                        float sq = Vector2.Dot(new Vector2(q.X, q.Z) - origin, along);
                        Clip(sp, p.Y, sq, q.Y, from, to, ref tLow, ref tHigh);
                    }

                    for (int iy = First(tLow); tLow <= tHigh && iy <= Last(tHigh); iy++)
                    {
                        Add(ix, iy, iz, camera, points, voxels);
                    }
                }
            }
        }

        /// <summary>Ajoute le centre de chaque voxel du volume d'un plan horizontal, du sol à sa hauteur.</summary>
        public void AddColumn(in HorizontalPlane plane, float floor, Vector3 camera, List<Vector3> points) => AddColumn(plane, floor, camera, points, null);

        /// <summary>Même chose, indices des voxels au lieu de leurs centres (<see cref="PlaneVolumes"/>).</summary>
        internal void AddColumn(in HorizontalPlane plane, float floor, Vector3 camera, List<VoxelIndex> voxels) => AddColumn(plane, floor, camera, null, voxels);

        void AddColumn(in HorizontalPlane plane, float floor, Vector3 camera, List<Vector3> points, List<VoxelIndex> voxels)
        {
            int bottom = FloorLayer(floor);
            int top = Last(plane.Height);
            for (int iz = First(plane.MinZ); iz <= Last(plane.MaxZ); iz++)
            {
                for (int ix = First(plane.MinX); ix <= Last(plane.MaxX); ix++)
                {
                    Visited++;
                    if (!plane.Contains((ix + 0.5f) * _voxel, (iz + 0.5f) * _voxel))
                    {
                        continue;
                    }

                    for (int iy = bottom; iy <= top; iy++)
                    {
                        Add(ix, iy, iz, camera, points, voxels);
                    }
                }
            }
        }

        void Validate()
        {
            if (!(Thickness > 2f * Inset) || !(MinHeightAboveFloor >= 0f) || float.IsInfinity(Thickness + MinHeightAboveFloor))
            {
                throw new InvalidOperationException("Épaisseur ou hauteur minimale hors domaine.");
            }
        }

        /// <summary>Premier voxel qui mord strictement au-delà de <paramref name="low"/>.</summary>
        int First(float low) => (int)MathF.Floor(low / _voxel);

        /// <summary>Dernier voxel qui mord strictement en deçà de <paramref name="high"/>.</summary>
        int Last(float high) => (int)MathF.Ceiling(high / _voxel) - 1;

        void Add(int ix, int iy, int iz, Vector3 camera, List<Vector3> points, List<VoxelIndex> voxels)
        {
            Visited++;
            var center = new Vector3((ix + 0.5f) * _voxel, (iy + 0.5f) * _voxel, (iz + 0.5f) * _voxel);
            if (Vector3.DistanceSquared(center, camera) <= _keepRadius * _keepRadius)
            {
                if (voxels != null)
                {
                    voxels.Add(new VoxelIndex(ix, iy, iz));
                }
                else
                {
                    points.Add(center);
                }
            }
        }

        /// <summary>Étend [<paramref name="low"/> ; <paramref name="high"/>] des valeurs de w prises
        /// par le segment (pu, pw)–(qu, qw) pour u dans [<paramref name="from"/> ; <paramref name="to"/>].</summary>
        static void Clip(float pu, float pw, float qu, float qw, float from, float to, ref float low, ref float high)
        {
            float uMin = MathF.Min(pu, qu), uMax = MathF.Max(pu, qu);
            if (uMax < from || uMin > to || !(from <= to))
            {
                return;
            }

            float wa = pw, wb = qw;
            if (uMax - uMin > 1e-6f)
            {
                float slope = (qw - pw) / (qu - pu);
                wa = pw + ((MathF.Max(from, uMin) - pu) * slope);
                wb = pw + ((MathF.Min(to, uMax) - pu) * slope);
            }

            low = MathF.Min(low, MathF.Min(wa, wb));
            high = MathF.Max(high, MathF.Max(wa, wb));
        }
    }
}
