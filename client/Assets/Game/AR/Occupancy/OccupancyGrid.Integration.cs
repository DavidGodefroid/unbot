using System;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <content>Intégration d'une image de profondeur (annexe E, étapes 2 à 8).</content>
    public sealed partial class OccupancyGrid
    {
        /// <summary>
        /// Intègre une image : échantillonne la grille de points des réglages, écarte les mesures
        /// de confiance ou de profondeur hors bornes, ajoute 1 au voxel de chaque point et retire
        /// 1 à chaque voxel traversé par son rayon jusqu'à la marge d'arrêt (une fois par rayon,
        /// jamais au voxel que ce rayon touche), puis appelle <see cref="Commit"/> avec la
        /// position de la caméra. Une image dont la pose n'est pas finie est ignorée. Ne lit et
        /// ne garde rien d'autre que les tableaux reçus.
        /// </summary>
        /// <exception cref="ArgumentException">Tableaux, dimensions ou focales incohérents.</exception>
        public void Integrate(in DepthFrame frame)
        {
            int width = frame.Width;
            int height = frame.Height;
            float[] depth = frame.Depth;
            byte[] confidence = frame.Confidence;
            long pixels = (long)width * height;
            if (depth == null || width < 1 || height < 1 || depth.Length < pixels
                || (confidence != null && confidence.Length < pixels) || !(frame.Fx > 0f) || !(frame.Fy > 0f))
            {
                throw new ArgumentException("Image de profondeur incohérente.", nameof(frame));
            }

            Vector3 camera = frame.ImagePose.Position;
            Quaternion rotation = frame.ImagePose.Rotation;
            Vector3 right = Vector3.Transform(Vector3.UnitX, rotation);
            Vector3 up = Vector3.Transform(Vector3.UnitY, rotation);
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, rotation);
            if (!_layout.TryVoxel(camera, out _, out _, out _) || float.IsNaN(right.X + up.Y + forward.Z))
            {
                return;
            }

            int columns = Math.Min(_settings.SampleColumns, width);
            int rows = Math.Min(_settings.SampleRows, height);
            byte minConfidence = (byte)_settings.MinConfidence;
            float step = _settings.CarveStep;
            int bias = _layout.IndexLimit;
            double startX = _layout.ToVoxels(camera.X) + bias;
            double startY = _layout.ToVoxels(camera.Y) + bias;
            double startZ = _layout.ToVoxels(camera.Z) + bias;
            for (int j = 0; j < rows; j++)
            {
                int v = (int)((j + 0.5f) * height / rows);
                Vector3 rowRay = forward - (up * ((v + 0.5f - frame.Cy) / frame.Fy));
                for (int i = 0; i < columns; i++)
                {
                    int u = (int)((i + 0.5f) * width / columns);
                    int pixel = (v * width) + u;
                    float d = depth[pixel];
                    if (!(d >= _settings.MinDepth && d <= _settings.MaxDepth)
                        || (confidence != null && confidence[pixel] < minConfidence))
                    {
                        continue;
                    }

                    // ray a une composante 1 sur l'axe optique : ray * d est le point mesuré.
                    Vector3 ray = rowRay + (right * ((u + 0.5f - frame.Cx) / frame.Fx));
                    if (!_layout.TryVoxel(camera + (ray * d), out int hitX, out int hitY, out int hitZ))
                    {
                        continue;
                    }

                    Add(hitX, hitY, hitZ, 1);

                    // Parcours en unités de voxel (même conversion que partout ailleurs), décalées
                    // pour rester positives : la troncature vaut alors un arrondi vers le bas.
                    float scale = ray.Length();
                    double stride = _layout.ToVoxels(step / scale);
                    int steps = (int)MathF.Floor(((d * scale) - _settings.CarveStopBeforeHit) / step);
                    int lastX = int.MinValue;
                    int lastY = 0;
                    int lastZ = 0;
                    for (int n = 0; n <= steps; n++)
                    {
                        int x = (int)(startX + (ray.X * stride * n)) - bias;
                        int y = (int)(startY + (ray.Y * stride * n)) - bias;
                        int z = (int)(startZ + (ray.Z * stride * n)) - bias;
                        if ((x == lastX && y == lastY && z == lastZ) || (x == hitX && y == hitY && z == hitZ))
                        {
                            continue;
                        }

                        lastX = x;
                        lastY = y;
                        lastZ = z;
                        Add(x, y, z, -1);
                    }
                }
            }

            Commit(camera);
        }
    }
}
