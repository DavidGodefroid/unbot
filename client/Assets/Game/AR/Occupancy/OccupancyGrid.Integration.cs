using System;
using System.Numerics;

namespace Game.AR.Occupancy
{
    /// <content>Intégration d'une image de profondeur (annexe E, étapes 2 à 8).</content>
    public sealed partial class OccupancyGrid
    {
        /// <summary>Plancher du cosinus d'incidence : au-delà de 89°, la marge d'arrêt ne
        /// grandit plus (5,7 m pour un voxel de 10 cm, plus que la portée d'une mesure).</summary>
        const float MinCosine = 0.0175f;

        /// <summary>Écart minimal entre un échantillon et les voisins qui servent à estimer
        /// l'orientation de la surface, en côtés de voxel.</summary>
        const float SurfaceBaselineInVoxels = 0.5f;

        /// <summary>Écart de profondeur toléré entre un échantillon et le prolongement de ses
        /// voisins pour qu'ils soient sur le même plan : cette valeur en mètres, plus
        /// <see cref="SameSurfaceRelativeTolerance"/> fois la profondeur. Trois fois le bruit
        /// de profondeur attendu (1 cm), loin des décimètres d'un pixel mixte.</summary>
        const float SameSurfaceTolerance = 0.03f;

        const float SameSurfaceRelativeTolerance = 0.01f;

        /// <summary>Un écart au voisin plus grand que ce multiple de l'écart entre les deux
        /// voisins du même côté est un saut de profondeur.</summary>
        const float JumpRatio = 2f;

        const int SideMissing = 0;
        const int SideJump = 1;
        const int SideContinuous = 2;
        const int SideFits = 3;

        /// <summary>Voir <see cref="SettleNoisyHits"/>.</summary>
        const int NoisyHitRatio = 4;

        float[] _samples;
        int[] _hitPairs;
        int _hitPairCount;

        /// <summary>
        /// Intègre une image : échantillonne la grille de points des réglages, écarte les mesures
        /// de confiance ou de profondeur hors bornes, ajoute 1 au voxel de chaque point et retire
        /// 1 à chaque voxel traversé par son rayon jusqu'à la marge d'arrêt (une fois par rayon,
        /// jamais au voxel que ce rayon touche), puis appelle <see cref="Commit"/> avec la
        /// position de la caméra. Avec <see cref="IntegrationRule.SurfaceAware"/>, le voxel
        /// touché et la marge d'arrêt tiennent compte de l'orientation de la surface, et un
        /// pixel mixte ne touche aucun voxel (<see cref="TrySurface"/>). Une image dont la pose
        /// n'est pas finie est ignorée. Ne lit et ne garde rien d'autre que les tableaux reçus.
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
                    bool mixed = false;
                    bool oriented = false;
                    Vector3 inward = default;
                    if (surfaceAware && TrySurface(in frame, i, j, columns, rows, out Vector3 normal, out float cosine, out bool acrossJump, out mixed))
                    {
                        // À la distance s de la mesure le long du rayon, on est à s × cosinus du
                        // plan de la surface : le rayon s'arrête à un voxel au moins de ce plan,
                        // et à la marge d'arrêt au moins le long du rayon. Un voxel suffit à
                        // protéger celui que la surface entame ; une marge plus grande laissait
                        // plein le voxel suivant (bas d'une caisse retirée, à 10-20 cm du sol,
                        // vu par les rayons qui touchent le sol). Avec un voisin pris à travers
                        // un saut de profondeur, la normale est incertaine : elle n'allonge pas
                        // la marge.
                        oriented = !acrossJump;
                        stop = oriented ? MathF.Max(stop, _layout.VoxelSize / cosine) : stop;
                        inward = (right * normal.X) + (up * normal.Y) + (forward * normal.Z);
                        hit += inward * _settings.HitInset;
                    }

                    if (!_layout.TryVoxel(hit, out int hitX, out int hitY, out int hitZ))
                    {
                        continue;
                    }

                    if (mixed)
                    {
                        // Pixel mixte : sa profondeur n'est celle d'aucune surface, aucun voxel
                        // n'est touché. Son rayon a bien traversé l'espace devant lui.
                        hitX = int.MinValue;
                    }
                    else
                    {
                        Add(hitX, hitY, hitZ, HitMark);
                        if (oriented && _layout.TryVoxel(hit + (inward * _layout.VoxelSize), out int deepX, out int deepY, out int deepZ))
                        {
                            RememberHit(hitX, hitY, hitZ, deepX, deepY, deepZ);
                        }
                    }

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

            SettleNoisyHits();
            Commit(camera);
        }

        /// <summary>Note, pour <see cref="SettleNoisyHits"/>, le voxel touché par une mesure et
        /// celui qui est un voxel plus loin dans la surface, le long de sa normale.</summary>
        void RememberHit(int x, int y, int z, int deepX, int deepY, int deepZ)
        {
            if (_hitPairs == null || _hitPairCount + 6 > _hitPairs.Length)
            {
                Array.Resize(ref _hitPairs, Math.Max(6 * _settings.SampleColumns * _settings.SampleRows, 2 * (_hitPairCount + 6)));
            }

            _hitPairs[_hitPairCount++] = x;
            _hitPairs[_hitPairCount++] = y;
            _hitPairs[_hitPairCount++] = z;
            _hitPairs[_hitPairCount++] = deepX;
            _hitPairs[_hitPairCount++] = deepY;
            _hitPairs[_hitPairCount++] = deepZ;
        }

        /// <summary>
        /// Bruit de profondeur devant une surface : une mesure est comptée dans le voxel situé
        /// un voxel plus loin le long de la normale si, dans la même image, celui-ci reçoit
        /// <see cref="NoisyHitRatio"/> fois plus de mesures que le sien, ou simplement plus de
        /// mesures alors qu'il est déjà plein et que le sien ne l'est pas encore. Le voxel libre
        /// devant un mur posé sur une limite de voxel ne se remplit donc plus avec la queue du
        /// bruit. Un voxel que la surface entame vraiment reçoit la majorité des mesures et les
        /// garde ; un objet qui apparaît devant un mur le cache, donc le voxel du mur ne reçoit
        /// plus rien et rien n'est déplacé.
        /// </summary>
        void SettleNoisyHits()
        {
            for (int n = 0; n < _hitPairCount; n += 6)
            {
                int x = _hitPairs[n];
                int y = _hitPairs[n + 1];
                int z = _hitPairs[n + 2];
                int deepX = _hitPairs[n + 3];
                int deepY = _hitPairs[n + 4];
                int deepZ = _hitPairs[n + 5];
                int hits = Hits(x, y, z, out int count);
                int deepHits = Hits(deepX, deepY, deepZ, out int deepCount);
                bool outnumbered = hits * NoisyHitRatio <= deepHits;
                bool inFrontOfAKnownSurface = hits < deepHits && deepCount >= _settings.FullThreshold && count < _settings.FullThreshold;
                if ((x != deepX || y != deepY || z != deepZ) && hits > 0 && (outnumbered || inFrontOfAKnownSurface))
                {
                    Add(x, y, z, -HitMark);
                    Add(deepX, deepY, deepZ, HitMark);
                }
            }

            _hitPairCount = 0;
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
        /// et un voisin de colonne pris de préférence sur la même surface que lui
        /// (<see cref="Neighbour"/>). Faux s'il manque un voisin sur un des deux axes, si les
        /// trois points sont alignés ou si l'échantillon est un pixel mixte : il suit alors la
        /// règle <see cref="IntegrationRule.HitProtects"/>, sans correction de surface.
        /// </summary>
        /// <param name="normal">Normale unitaire qui s'éloigne de la caméra, repère de l'image.</param>
        /// <param name="cosine">Cosinus de l'angle entre le rayon et la normale, au moins
        /// <see cref="MinCosine"/> : 1 de face, proche de 0 en incidence rasante.</param>
        /// <param name="acrossJump">Vrai si un des voisins est de l'autre côté d'un saut de
        /// profondeur (bord net d'un objet mince, mesure isolée) : la normale est incertaine,
        /// elle ne sert qu'à enfoncer la mesure vers l'intérieur de l'objet.</param>
        /// <param name="mixed">Vrai pour un pixel mixte : au bord d'un objet, une profondeur
        /// intermédiaire entre l'objet et le fond, qui n'est celle d'aucune surface. L'appelant
        /// ne touche alors aucun voxel. Limite : des pixels mixtes de même profondeur sur
        /// plusieurs lignes ou colonnes voisines ne se distinguent pas d'un objet mince.</param>
        bool TrySurface(
            in DepthFrame frame, int i, int j, int columns, int rows, out Vector3 normal, out float cosine, out bool acrossJump, out bool mixed)
        {
            int index = (j * columns) + i;
            float d = _samples[index];

            // Voisins pris assez loin pour que les points soient écartés d'un demi-voxel au
            // moins : à courte distance, deux échantillons voisins sont à moins d'un centimètre
            // l'un de l'autre et le bruit de mesure déciderait seul de l'orientation.
            float baseline = SurfaceBaselineInVoxels * _layout.VoxelSize;
            int ki = Math.Max(1, (int)MathF.Ceiling(baseline * frame.Fx * columns / (frame.Width * d)));
            int kj = Math.Max(1, (int)MathF.Ceiling(baseline * frame.Fy * rows / (frame.Height * d)));
            int di = Neighbour(index, i, columns, ki, 1, frame.Width, out int rowSides, out bool rowAcrossJump);
            int dj = Neighbour(index, j, rows, kj, columns, frame.Height, out int columnSides, out bool columnAcrossJump);
            normal = default;
            cosine = 1f;
            acrossJump = rowAcrossJump || columnAcrossJump;

            // Un saut des deux côtés sur un axe, sans plan reconnu dans aucune autre direction :
            // pixel mixte. Un objet mince (poteau) ou une face vue en biais (bande étroite
            // entre deux autres surfaces) ont aussi un saut de chaque côté, mais ils se
            // prolongent sur l'autre axe ou en diagonale.
            mixed = ((rowSides == SideJump && columnSides != SideFits) || (columnSides == SideJump && rowSides != SideFits))
                && !FitsAlong(index, i, j, columns, rows, ki, kj) && !FitsAlong(index, i, j, columns, rows, -ki, -kj)
                && !FitsAlong(index, i, j, columns, rows, ki, -kj) && !FitsAlong(index, i, j, columns, rows, -ki, kj);
            if (di == 0 || dj == 0 || mixed)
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

        /// <summary>
        /// Voisin de l'échantillon <paramref name="index"/> sur un axe de la grille
        /// d'échantillons, à <paramref name="k"/> pas : rend +k, -k, ou 0 s'il n'y a de mesure
        /// d'aucun côté. Chaque côté est classé par <see cref="Side"/> ; le meilleur l'emporte,
        /// et à classe égale le voisin de profondeur la plus proche.
        /// </summary>
        /// <param name="at">Rang de l'échantillon sur l'axe.</param>
        /// <param name="count">Nombre d'échantillons sur l'axe.</param>
        /// <param name="stride">Écart d'indice entre deux échantillons voisins sur l'axe.</param>
        /// <param name="pixels">Taille de l'image sur l'axe, en pixels.</param>
        /// <param name="sides">Classe du meilleur côté ; <see cref="SideJump"/> seulement si
        /// les deux côtés sont des sauts, <see cref="SideMissing"/> si l'un manque.</param>
        /// <param name="acrossJump">Vrai si le voisin rendu est de l'autre côté d'un saut.</param>
        int Neighbour(int index, int at, int count, int k, int stride, int pixels, out int sides, out bool acrossJump)
        {
            float d = _samples[index];
            float before = at >= k ? _samples[index - (k * stride)] : 0f;
            float after = at + k < count ? _samples[index + (k * stride)] : 0f;
            float before2 = at >= 2 * k ? _samples[index - (2 * k * stride)] : 0f;
            float after2 = at + (2 * k) < count ? _samples[index + (2 * k * stride)] : 0f;

            // Les échantillons ne sont pas toujours à pas constant en pixels : les écarts
            // réels entrent dans le prolongement.
            int here = SamplePixel(at, count, pixels);
            int pixelBefore = SamplePixel(at - k, count, pixels);
            int pixelAfter = SamplePixel(at + k, count, pixels);
            int sideBefore = Side(d, before, before2, (float)(here - pixelBefore) / (pixelBefore - SamplePixel(at - (2 * k), count, pixels)));
            int sideAfter = Side(d, after, after2, (float)(pixelAfter - here) / (SamplePixel(at + (2 * k), count, pixels) - pixelAfter));
            int best = Math.Max(sideBefore, sideAfter);
            sides = best == SideJump && sideBefore != sideAfter ? SideMissing : best;
            acrossJump = best == SideJump;
            if (best == SideMissing)
            {
                return 0;
            }

            return sideAfter == best && (sideBefore != best || MathF.Abs(after - d) <= MathF.Abs(before - d)) ? k : -k;
        }

        /// <summary>Vrai si l'échantillon (i, j) est sur le plan de ses deux voisins pris en
        /// diagonale, à (stepI, stepJ) puis au double. Les pas en pixels sont supposés égaux.</summary>
        bool FitsAlong(int index, int i, int j, int columns, int rows, int stepI, int stepJ)
        {
            int farI = i + (2 * stepI);
            int farJ = j + (2 * stepJ);
            if (farI < 0 || farI >= columns || farJ < 0 || farJ >= rows)
            {
                return false;
            }

            int offset = (stepJ * columns) + stepI;
            return Side(_samples[index], _samples[index + offset], _samples[index + (2 * offset)], 1f) == SideFits;
        }

        /// <summary>
        /// Classe un côté de l'échantillon de profondeur <paramref name="d"/> d'après ses deux
        /// voisins de ce côté, <paramref name="near"/> puis <paramref name="far"/> (0 = pas de
        /// mesure) ; <paramref name="ratio"/> est le rapport de leurs deux pas, en pixels.
        /// <list type="bullet">
        /// <item><see cref="SideFits"/> : même plan. L'inverse de la profondeur d'un plan varie
        /// linéairement le long d'une ligne de l'image, quelle que soit l'incidence : la
        /// profondeur de l'échantillon est celle que prolongent les deux voisins, à
        /// <see cref="SameSurfaceTolerance"/> près. Mur rasant, bord net d'un objet (côté objet),
        /// arête (côté du plan de l'échantillon).</item>
        /// <item><see cref="SideJump"/> : saut. L'écart au premier voisin dépasse un voxel et
        /// <see cref="JumpRatio"/> fois l'écart entre les deux voisins : ce côté est une autre
        /// surface, devant ou derrière.</item>
        /// <item><see cref="SideContinuous"/> : ni l'un ni l'autre (arête vue de l'autre plan,
        /// bruit de mesure).</item>
        /// </list>
        /// Un pixel mixte, dont la profondeur tombe entre un objet et le fond, a un saut de
        /// chaque côté.
        /// </summary>
        int Side(float d, float near, float far, float ratio)
        {
            if (near == 0f)
            {
                return SideMissing;
            }

            float step = MathF.Abs(d - near);
            if (far == 0f)
            {
                return step > _layout.VoxelSize ? SideJump : SideContinuous;
            }

            float inverse = (1f / near) + (((1f / near) - (1f / far)) * ratio);
            if (inverse > 0f && MathF.Abs(d - (1f / inverse)) <= SameSurfaceTolerance + (SameSurfaceRelativeTolerance * d))
            {
                return SideFits;
            }

            return step > _layout.VoxelSize && step > JumpRatio * MathF.Abs(near - far) ? SideJump : SideContinuous;
        }

        /// <summary>Pixel lu par l'échantillon de rang <paramref name="n"/> sur un axe.</summary>
        static int SamplePixel(int n, int count, int pixels)
        {
            return (int)((n + 0.5f) * pixels / count);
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
