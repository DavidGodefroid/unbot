using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;

namespace Game.AR.World
{
    /// <summary>
    /// Estime la hauteur du sol dans le repère de la session (annexe E : « le plus grand plan
    /// horizontal détecté sous la caméra »). Un sol est souvent détecté en plusieurs plans : les
    /// plans de même hauteur, à la tolérance près, forment un niveau, et le niveau de plus
    /// grande aire sous la caméra l'emporte (le plus bas en cas d'égalité).
    /// <para>Repli sans plan : histogramme des hauteurs des voxels pleins sous la caméra. La
    /// couche la plus peuplée est le sol ; sa hauteur est affinée par la moyenne pondérée avec
    /// ses deux voisines. Limites : précision d'un demi-voxel, et une grande table vue seule,
    /// sans sol autour, serait prise pour le sol tant qu'aucun plan n'arrive.</para>
    /// Un seul thread à la fois ; aucune allocation après la première estimation.
    /// </summary>
    public sealed class FloorEstimate
    {
        readonly WorldSettings _settings;
        readonly List<VoxelIndex> _voxels = new List<VoxelIndex>();
        int[] _histogram = Array.Empty<int>();

        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public FloorEstimate(WorldSettings settings = null)
        {
            _settings = (settings ?? new WorldSettings()).ValidatedCopy();
        }

        /// <summary>Hauteur du sol d'après les plans, sinon d'après les voxels. Faux si ni les
        /// uns ni les autres ne permettent de conclure.</summary>
        /// <param name="planes">Plans horizontaux détectés ; peut être <c>null</c>.</param>
        /// <param name="snapshot">Instantané de la grille d'occupation ; peut être <c>null</c>.</param>
        /// <param name="camera">Position de la caméra, repère de la session.</param>
        /// <param name="height">Hauteur du sol, repère de la session.</param>
        public bool TryEstimate(IReadOnlyList<HorizontalPlane> planes, OccupancySnapshot snapshot, Vector3 camera, out float height)
        {
            return TryFromPlanes(planes, camera.Y, out height) || TryFromVoxels(snapshot, camera, out height);
        }

        /// <summary>Hauteur moyenne, pondérée par l'aire, du niveau de plus grande aire parmi
        /// les plans situés sous la caméra.</summary>
        public bool TryFromPlanes(IReadOnlyList<HorizontalPlane> planes, float cameraY, out float height)
        {
            height = 0f;
            float limit = cameraY - _settings.FloorMinDrop;
            float tolerance = _settings.FloorLevelTolerance;
            float bestArea = 0f;
            int count = planes != null ? planes.Count : 0;
            for (int n = 0; n < count; n++)
            {
                float level = planes[n].Height;
                if (!(level <= limit) || !(planes[n].Area > 0f))
                {
                    continue;
                }

                float area = 0f;
                float weighted = 0f;
                for (int m = 0; m < count; m++)
                {
                    HorizontalPlane other = planes[m];
                    if (other.Area > 0f && other.Height <= limit && MathF.Abs(other.Height - level) <= tolerance)
                    {
                        area += other.Area;
                        weighted += other.Area * other.Height;
                    }
                }

                float mean = weighted / area;
                if (area > bestArea || (area == bestArea && mean < height))
                {
                    bestArea = area;
                    height = mean;
                }
            }

            return bestArea > 0f;
        }

        /// <summary>Hauteur de la couche de voxels pleins la plus peuplée sous la caméra.</summary>
        public bool TryFromVoxels(OccupancySnapshot snapshot, Vector3 camera, out float height)
        {
            height = 0f;
            float sum = camera.X + camera.Y + camera.Z;
            if (snapshot == null || float.IsNaN(sum) || float.IsInfinity(sum))
            {
                return false;
            }

            float size = snapshot.VoxelSize;
            float bottom = camera.Y - _settings.FloorSearchDrop;
            _voxels.Clear();
            snapshot.CopyFullVoxels(bottom, camera.Y - _settings.FloorMinDrop, _voxels);
            int first = (int)MathF.Floor(bottom / size) - 1;
            int layers = (int)MathF.Ceiling((_settings.FloorSearchDrop - _settings.FloorMinDrop) / size) + 4;
            if (_histogram.Length < layers)
            {
                _histogram = new int[layers];
            }

            Array.Clear(_histogram, 0, _histogram.Length);
            float radius = _settings.FloorSearchRadius;
            for (int n = 0; n < _voxels.Count; n++)
            {
                VoxelIndex voxel = _voxels[n];
                float dx = ((voxel.X + 0.5f) * size) - camera.X;
                float dz = ((voxel.Z + 0.5f) * size) - camera.Z;
                int layer = voxel.Y - first;
                if ((dx * dx) + (dz * dz) <= radius * radius && layer >= 1 && layer < layers - 1)
                {
                    _histogram[layer]++;
                }
            }

            int best = 0;
            for (int layer = 1; layer < layers - 1; layer++)
            {
                if (_histogram[layer] > _histogram[best])
                {
                    best = layer;
                }
            }

            if (best == 0 || _histogram[best] < _settings.FloorMinVoxels)
            {
                return false;
            }

            // Une surface posée entre deux couches les remplit toutes les deux : la moyenne
            // pondérée des centres retombe alors sur leur limite commune.
            float total = _histogram[best - 1] + _histogram[best] + _histogram[best + 1];
            float offset = (_histogram[best + 1] - _histogram[best - 1]) / total;
            height = (first + best + 0.5f + offset) * size;
            return true;
        }
    }
}
