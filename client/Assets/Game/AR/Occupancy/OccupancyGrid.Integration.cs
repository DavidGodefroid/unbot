using System;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <content>Intégration d'une image de profondeur (annexe E, étapes 2 à 8).</content>
    public sealed partial class OccupancyGrid
    {
        /// <summary>Plancher du cosinus d'incidence : au-delà de 89°, la marge d'arrêt ne
        /// grandit plus (8,6 m pour 15 cm, plus que la portée d'une mesure).</summary>
        const float MinCosine = 0.0175f;

        /// <summary>Écart minimal entre un échantillon et les voisins qui servent à estimer
        /// l'orientation de la surface, en côtés de voxel.</summary>
        const float SurfaceBaselineInVoxels = 0.5f;

        float[] _samples;

        /// <summary>
        /// Intègre une image : échantillonne la grille de points des réglages, écarte les mesures
        /// de confiance ou de profondeur hors bornes, ajoute 1 au voxel de chaque point et retire
        /// 1 à chaque voxel traversé par son rayon jusqu'à la marge d'arrêt (une fois par rayon,
        /// jamais au voxel que ce rayon touche), puis appelle <see cref="Commit"/> avec la
        /// position de la caméra. Avec <see cref="IntegrationRule.SurfaceAware"/>, le voxel
        /// touché et la marge d'arrêt tiennent compte de l'orientation de la surface
        /// (<see cref="TrySurface"/>). Une image dont la pose n'est pas finie est ignorée. Ne lit
        /// et ne garde rien d'autre que les tableaux reçus.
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
            ReadSamples(in frame, columns, rows);
            bool surfaceAware = _settings.Rule == IntegrationRule.SurfaceAware;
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
                    float d = _samples[(j * columns) + i];
                    if (d == 0f)
                    {
                        continue;
                    }

                    // ray a une composante 1 sur l'axe optique : ray * d est le point mesuré.
                    int u = (int)((i + 0.5f) * width / columns);
                    Vector3 ray = rowRay + (right * ((u + 0.5f - frame.Cx) / frame.Fx));
                    Vector3 hit = camera + (ray * d);
                    float stop = _settings.CarveStopBeforeHit;
                    if (surfaceAware && TrySurface(in frame, i, j, columns, rows, out Vector3 normal, out float cosine))
                    {
                        // À la distance s de la mesure le long du rayon, on est à s × cosinus du
                        // plan de la surface : la marge d'arrêt est comptée depuis ce plan.
                        stop /= cosine;
                        hit += ((right * normal.X) + (up * normal.Y) + (forward * normal.Z)) * _settings.HitInset;
                    }

                    if (!_layout.TryVoxel(hit, out int hitX, out int hitY, out int hitZ))
                    {
                        continue;
                    }

                    Add(hitX, hitY, hitZ, HitMark);

                    // Parcours en unités de voxel (même conversion que partout ailleurs), décalées
                    // pour rester positives : la troncature vaut alors un arrondi vers le bas.
                    float scale = ray.Length();
                    double stride = _layout.ToVoxels(step / scale);
                    int steps = (int)MathF.Floor(((d * scale) - stop) / step);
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
                        Add(x, y, z, FreeMark);
                    }
                }
            }

            Commit(camera);
        }

        /// <summary>Range dans <see cref="_samples"/> la profondeur de chaque échantillon retenu
        /// (annexe E, étapes 2 et 3), 0 pour les autres.</summary>
        void ReadSamples(in DepthFrame frame, int columns, int rows)
        {
            if (_samples == null || _samples.Length < columns * rows)
            {
                _samples = new float[columns * rows];
            }

            float[] depth = frame.Depth;
            byte[] confidence = frame.Confidence;
            byte minConfidence = (byte)_settings.MinConfidence;
            for (int j = 0; j < rows; j++)
            {
                int row = (int)((j + 0.5f) * frame.Height / rows) * frame.Width;
                for (int i = 0; i < columns; i++)
                {
                    int pixel = row + (int)((i + 0.5f) * frame.Width / columns);
                    float d = depth[pixel];
                    bool kept = d >= _settings.MinDepth && d <= _settings.MaxDepth
                        && (confidence == null || confidence[pixel] >= minConfidence);
                    _samples[(j * columns) + i] = kept ? d : 0f;
                }
            }
        }

        /// <summary>
        /// Orientation de la surface autour de l'échantillon (i, j), d'après un voisin de ligne
        /// et un voisin de colonne. Sur chaque axe, le voisin retenu est celui dont la
        /// profondeur est la plus proche : au bord d'un objet, c'est celui qui est sur l'objet.
        /// Faux s'il manque un voisin sur un des deux axes ou si les trois points sont alignés :
        /// l'échantillon suit alors la règle sans correction.
        /// </summary>
        /// <param name="normal">Normale unitaire qui s'éloigne de la caméra, repère de l'image.</param>
        /// <param name="cosine">Cosinus de l'angle entre le rayon et la normale, au moins
        /// <see cref="MinCosine"/> : 1 de face, proche de 0 en incidence rasante.</param>
        bool TrySurface(in DepthFrame frame, int i, int j, int columns, int rows, out Vector3 normal, out float cosine)
        {
            int index = (j * columns) + i;
            float d = _samples[index];

            // Voisins pris assez loin pour que les points soient écartés d'un demi-voxel au
            // moins : à courte distance, deux échantillons voisins sont à moins d'un centimètre
            // l'un de l'autre et le bruit de mesure déciderait seul de l'orientation.
            float baseline = SurfaceBaselineInVoxels * _layout.VoxelSize;
            int ki = Math.Max(1, (int)MathF.Ceiling(baseline * frame.Fx * columns / (frame.Width * d)));
            int kj = Math.Max(1, (int)MathF.Ceiling(baseline * frame.Fy * rows / (frame.Height * d)));
            float left = i >= ki ? _samples[index - ki] : 0f;
            float right = i + ki < columns ? _samples[index + ki] : 0f;
            float above = j >= kj ? _samples[index - (kj * columns)] : 0f;
            float below = j + kj < rows ? _samples[index + (kj * columns)] : 0f;
            int di = right != 0f && (left == 0f || MathF.Abs(right - d) <= MathF.Abs(left - d)) ? ki : -ki;
            int dj = below != 0f && (above == 0f || MathF.Abs(below - d) <= MathF.Abs(above - d)) ? kj : -kj;
            normal = default;
            cosine = 1f;
            if ((di < 0 && left == 0f) || (dj < 0 && above == 0f))
            {
                return false;
            }

            Vector3 point = SamplePoint(in frame, i, j, columns, rows);
            Vector3 alongRow = SamplePoint(in frame, i + di, j, columns, rows) - point;
            Vector3 alongColumn = SamplePoint(in frame, i, j + dj, columns, rows) - point;
            Vector3 cross = Vector3.Cross(alongRow, alongColumn);
            float length = cross.Length();
            if (!(length > 0f))
            {
                return false;
            }

            float dot = Vector3.Dot(cross, point) / (length * point.Length());
            normal = cross * ((dot < 0f ? -1f : 1f) / length);
            cosine = MathF.Max(MathF.Abs(dot), MinCosine);
            return true;
        }

        /// <summary>Point mesuré par l'échantillon (i, j), repère de l'image.</summary>
        Vector3 SamplePoint(in DepthFrame frame, int i, int j, int columns, int rows)
        {
            int u = (int)((i + 0.5f) * frame.Width / columns);
            int v = (int)((j + 0.5f) * frame.Height / rows);
            float d = _samples[(j * columns) + i];
            return new Vector3((u + 0.5f - frame.Cx) / frame.Fx * d, -(v + 0.5f - frame.Cy) / frame.Fy * d, d);
        }
    }
}
