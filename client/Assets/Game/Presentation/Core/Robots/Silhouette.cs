using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Mesures de silhouette d'un assemblage de volumes. Voir <see cref="Silhouette"/>.</summary>
    public readonly struct SilhouetteReport
    {
        public SilhouetteReport(int groundPatches, int lateralPairs, bool hasHead, float aspect)
        {
            GroundPatches = groundPatches;
            LateralPairs = lateralPairs;
            HasHead = hasHead;
            Aspect = aspect;
        }

        /// <summary>Appuis au sol distincts (0 en vol).</summary>
        public int GroundPatches { get; }

        /// <summary>Paires symétriques d'appendices allongés, latéraux, hors sol et en haut du corps : des bras.</summary>
        public int LateralPairs { get; }

        /// <summary>Un volume étroit, centré, posé au-dessus des bras : une tête.</summary>
        public bool HasHead { get; }

        /// <summary>Hauteur sur largeur de face.</summary>
        public float Aspect { get; }

        /// <summary>La topologie humaine : deux appuis, une paire de bras, une tête au-dessus, et les
        /// proportions d'un corps humain debout (hauteur de 2 à 6 fois la largeur).</summary>
        public bool IsHumanoid => GroundPatches == 2 && LateralPairs == 1 && HasHead && Aspect >= 2f && Aspect <= 6f;
    }

    /// <summary>
    /// Détecteur de silhouette humaine (section 7 : « les robots ne ressemblent jamais à des humains »).
    /// Il ne lit que la géométrie (boîtes englobantes des volumes), jamais les rôles déclarés par le
    /// générateur : un modèle ne peut pas se dire non humain, il doit l'être. Seuils relatifs à la
    /// hauteur totale H : appui = volume qui descend à 2 % de H du bas, appuis fusionnés à moins de
    /// 2 % de H ; bras = volume trois fois plus long que large, qui ne touche pas le sol, centré au-dessus
    /// de 40 % de H et à plus de 10 % de H de l'axe, avec son symétrique ; tête = volume centré
    /// (à 5 % de H de l'axe), au-dessus du haut des bras, moins large que 60 % de l'écart des bras.
    /// </summary>
    public static class Silhouette
    {
        public static SilhouetteReport Analyze(RobotModel model)
        {
            _ = model ?? throw new ArgumentNullException(nameof(model));
            var boxes = new List<(Vector3, Vector3)>(model.Parts.Count);
            foreach (ModelPart part in model.Parts)
            {
                boxes.Add((part.Min, part.Max));
            }

            return Analyze(boxes, model.Config.Flies);
        }

        public static SilhouetteReport Analyze(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes, bool airborne)
        {
            _ = boxes ?? throw new ArgumentNullException(nameof(boxes));
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var (lo, hi) in boxes)
            {
                min = Vector3.Min(min, lo);
                max = Vector3.Max(max, hi);
            }

            float height = max.Y - min.Y;
            if (boxes.Count == 0 || !(height > 0f))
            {
                return default;
            }

            bool Grounded(int i) => boxes[i].Min.Y <= min.Y + (0.02f * height);
            int patches = airborne ? 0 : CountPatches(boxes, Grounded, 0.02f * height);

            var arms = new List<int>();
            for (int i = 0; i < boxes.Count; i++)
            {
                Vector3 center = (boxes[i].Min + boxes[i].Max) / 2f;
                if (Elongated(boxes[i].Max - boxes[i].Min) && !Grounded(i) && center.Y >= min.Y + (0.4f * height) && MathF.Abs(center.X) >= 0.1f * height)
                {
                    arms.Add(i);
                }
            }

            int pairs = 0;
            float armsTop = float.NegativeInfinity, span = 0f;
            var used = new bool[boxes.Count];
            foreach (int i in arms)
            {
                foreach (int j in arms)
                {
                    if (used[i] || used[j] || i == j || boxes[i].Min.X + boxes[i].Max.X <= 0f || !Mirrored(boxes[i], boxes[j], 0.03f * height))
                    {
                        continue;
                    }

                    used[i] = used[j] = true;
                    pairs++;
                    armsTop = MathF.Max(armsTop, MathF.Max(boxes[i].Max.Y, boxes[j].Max.Y));
                    span = MathF.Max(span, (boxes[i].Min.X + boxes[i].Max.X) / 2f - ((boxes[j].Min.X + boxes[j].Max.X) / 2f));
                }
            }

            bool head = false;
            foreach (var (lo, hi) in boxes)
            {
                head |= pairs > 0 && MathF.Abs((lo.X + hi.X) / 2f) <= 0.05f * height && lo.Y >= armsTop - (0.05f * height) && hi.X - lo.X <= 0.6f * span;
            }

            return new SilhouetteReport(patches, pairs, head, height / (max.X - min.X));
        }

        private static bool Elongated(Vector3 size)
        {
            float a = size.X, b = size.Y, c = size.Z;
            float longest = MathF.Max(a, MathF.Max(b, c));
            float middle = a + b + c - longest - MathF.Min(a, MathF.Min(b, c));
            return longest >= 3f * middle;
        }

        private static bool Mirrored((Vector3 Min, Vector3 Max) a, (Vector3 Min, Vector3 Max) b, float tolerance)
        {
            Vector3 ca = (a.Min + a.Max) / 2f, cb = (b.Min + b.Max) / 2f;
            Vector3 d = Vector3.Abs((a.Max - a.Min) - (b.Max - b.Min));
            return MathF.Abs(ca.X + cb.X) <= tolerance && MathF.Abs(ca.Y - cb.Y) <= tolerance && MathF.Abs(ca.Z - cb.Z) <= tolerance
                && d.X <= tolerance && d.Y <= tolerance && d.Z <= tolerance;
        }

        /// <summary>Composantes connexes des empreintes au sol (rectangles x, z) des volumes posés.</summary>
        private static int CountPatches(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes, Func<int, bool> grounded, float link)
        {
            var root = new int[boxes.Count];
            for (int i = 0; i < root.Length; i++)
            {
                root[i] = i;
            }

            int Find(int i) => root[i] == i ? i : root[i] = Find(root[i]);
            int count = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                if (!grounded(i))
                {
                    continue;
                }

                count++;
                for (int j = 0; j < i; j++)
                {
                    bool near = boxes[i].Min.X <= boxes[j].Max.X + link && boxes[j].Min.X <= boxes[i].Max.X + link
                        && boxes[i].Min.Z <= boxes[j].Max.Z + link && boxes[j].Min.Z <= boxes[i].Max.Z + link;
                    if (grounded(j) && near && Find(i) != Find(j))
                    {
                        root[Find(i)] = Find(j);
                        count--;
                    }
                }
            }

            return count;
        }
    }
}
