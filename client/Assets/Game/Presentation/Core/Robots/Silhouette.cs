using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Mesures de silhouette d'un assemblage de volumes. Voir <see cref="Silhouette"/>.</summary>
    public readonly struct SilhouetteReport
    {
        public SilhouetteReport(int groundPatches, bool hasTorso, bool hasHead, int armSides, float headingDegrees)
        {
            GroundPatches = groundPatches;
            HasTorso = hasTorso;
            HasHead = hasHead;
            ArmSides = armSides;
            HeadingDegrees = headingDegrees;
        }

        /// <summary>Appuis au sol distincts (0 en vol). Ne compte pas dans le jugement : un buste
        /// humain sur socle, trépied, chenille ou corps de cheval reste humain.</summary>
        public int GroundPatches { get; }

        /// <summary>Un tronc : volume plus haut que large, assez gros devant l'ensemble.</summary>
        public bool HasTorso { get; }

        /// <summary>Une tête : volume centré sur ce tronc, posé dessus, à ses proportions.</summary>
        public bool HasHead { get; }

        /// <summary>Côtés du tronc (0, 1 ou 2) d'où part, à hauteur d'épaule, un appendice hors sol : un bras.</summary>
        public int ArmSides { get; }

        /// <summary>Lacet (degrés) de la vue la plus humaine.</summary>
        public float HeadingDegrees { get; }

        /// <summary>Un buste humain : tronc, tête dessus, un bras de chaque côté.</summary>
        public bool IsHumanoid => HasTorso && HasHead && ArmSides == 2;
    }

    /// <summary>
    /// Détecteur de buste humain (section 7 : « les robots ne ressemblent jamais à des humains »). Ce
    /// n'est qu'un FILET contre les régressions grossières : la règle repose sur la revue humaine des
    /// captures de chaque robot (<c>client/README.md</c>). Il ne lit que la géométrie (boîtes
    /// englobantes des volumes), jamais les rôles déclarés par le générateur.
    /// </summary>
    /// <remarks>
    /// L'ensemble est examiné sous 24 lacets (pas de 15°) autour de son centre de masse ; dans
    /// chaque vue, x est la largeur. Seuils relatifs au tronc (hauteur h, largeur w) et à la hauteur
    /// totale H. Tronc : boîte au moins aussi haute que 0,8 w, d'au moins 0,2 H de haut et 0,12 H de
    /// large. Tête : boîte posée sur le tronc (bas entre son sommet moins 0,05 h et plus 0,35 h, pour
    /// un cou), centrée (écart de moins de 0,25 w en largeur et 0,5 de la profondeur du tronc), large
    /// de 0,25 à 1 w et haute de 0,2 à 1 h. Bras : chaîne de volumes reliés (contact à 2 % de H près),
    /// hors tronc et tête, qui montent au-dessus de 0,1 h (pas ce qui porte le tronc), qui touche le tronc avec le haut du contact au-dessus de 0,7 h, sur un
    /// côté (centre du contact à plus de 0,25 w de l'axe du tronc), qui ne touche pas le sol et
    /// s'étend sur au moins 0,35 h ; les deux bras sont deux chaînes distinctes. Aucune symétrie exigée : un bras tendu et l'autre le long du corps
    /// comptent. Les appuis au sol ne comptent pas.
    /// </remarks>
    public static class Silhouette
    {
        public const int Headings = 24;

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
            if (boxes.Count == 0)
            {
                return default;
            }

            var mass = Vector3.Zero;
            float volume = 0f, bottom = float.PositiveInfinity, top = float.NegativeInfinity;
            foreach (var (lo, hi) in boxes)
            {
                Vector3 size = hi - lo;
                float v = MathF.Max(size.X * size.Y * size.Z, 1e-9f);
                mass += v * (lo + hi) / 2f;
                volume += v;
                bottom = MathF.Min(bottom, lo.Y);
                top = MathF.Max(top, hi.Y);
            }

            float height = top - bottom;
            if (!(height > 0f))
            {
                return default;
            }

            mass /= volume;
            int patches = airborne ? 0 : CountPatches(boxes, bottom + (0.02f * height), 0.02f * height);
            SilhouetteReport best = new SilhouetteReport(patches, false, false, 0, 0f);
            var view = new (Vector3 Min, Vector3 Max)[boxes.Count];
            for (int k = 0; k < Headings; k++)
            {
                float degrees = k * 360f / Headings;
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f);
                for (int i = 0; i < boxes.Count; i++)
                {
                    view[i] = Turn(boxes[i], mass, turn);
                }

                SilhouetteReport report = Bust(view, bottom, height, patches, degrees, airborne);
                if (Score(report) > Score(best))
                {
                    best = report;
                }
            }

            return best;
        }

        private static int Score(SilhouetteReport r) => (r.HasTorso ? 1 : 0) + (r.HasHead ? 2 : 0) + (r.HasHead ? 2 * r.ArmSides : 0) + (r.IsHumanoid ? 10 : 0);

        /// <summary>Boîte englobante de la boîte tournée autour de l'axe vertical passant par <paramref name="pivot"/>.</summary>
        private static (Vector3, Vector3) Turn((Vector3 Min, Vector3 Max) box, Vector3 pivot, Quaternion turn)
        {
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vector3((c & 1) == 0 ? box.Min.X : box.Max.X, (c & 2) == 0 ? box.Min.Y : box.Max.Y, (c & 4) == 0 ? box.Min.Z : box.Max.Z);
                Vector3 p = pivot + Vector3.Transform(corner - pivot, turn);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }

            return (min, max);
        }

        /// <summary>Le meilleur buste d'une vue : chaque tronc possible, sa tête, ses bras.</summary>
        private static SilhouetteReport Bust((Vector3 Min, Vector3 Max)[] boxes, float bottom, float height, int patches, float degrees, bool airborne)
        {
            var best = new SilhouetteReport(patches, false, false, 0, degrees);
            for (int t = 0; t < boxes.Length; t++)
            {
                Vector3 size = boxes[t].Max - boxes[t].Min;
                if (size.Y < 0.8f * size.X || size.Y < 0.2f * height || size.X < 0.12f * height)
                {
                    continue;
                }

                int head = Head(boxes, t);
                int sides = head >= 0 ? ArmSides(boxes, t, head, bottom, height, airborne) : 0;
                var report = new SilhouetteReport(patches, true, head >= 0, sides, degrees);
                if (Score(report) > Score(best))
                {
                    best = report;
                }
            }

            return best;
        }

        private static int Head((Vector3 Min, Vector3 Max)[] boxes, int torso)
        {
            var (lo, hi) = boxes[torso];
            Vector3 size = hi - lo, center = (lo + hi) / 2f;
            for (int i = 0; i < boxes.Length; i++)
            {
                Vector3 s = boxes[i].Max - boxes[i].Min, c = (boxes[i].Min + boxes[i].Max) / 2f;
                bool onTop = boxes[i].Min.Y >= hi.Y - (0.05f * size.Y) && boxes[i].Min.Y <= hi.Y + (0.35f * size.Y);
                bool centred = MathF.Abs(c.X - center.X) <= 0.25f * size.X && MathF.Abs(c.Z - center.Z) <= 0.5f * size.Z;
                bool proportioned = s.X >= 0.25f * size.X && s.X <= size.X && s.Y >= 0.2f * size.Y && s.Y <= size.Y;
                if (i != torso && onTop && centred && proportioned)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Côtés du tronc portant un bras : 1 bit à gauche, 1 bit à droite, compté.</summary>
        private static int ArmSides((Vector3 Min, Vector3 Max)[] boxes, int torso, int head, float bottom, float height, bool airborne)
        {
            float link = 0.02f * height;
            var (lo, hi) = boxes[torso];
            Vector3 size = hi - lo, center = (lo + hi) / 2f;
            int[] chain = Chains(boxes, torso, head, lo.Y + (0.1f * size.Y), link);
            int left = -1, right = -1;
            for (int i = 0; i < boxes.Length; i++)
            {
                if (chain[i] < 0 || !Touch(boxes[i], boxes[torso], link))
                {
                    continue;
                }

                // Contact : intersection des deux boîtes élargies du jeu de contact.
                Vector3 cMin = Vector3.Max(boxes[i].Min, lo - new Vector3(link)), cMax = Vector3.Min(boxes[i].Max, hi + new Vector3(link));
                float side = ((cMin.X + cMax.X) / 2f) - center.X;
                if (cMax.Y < lo.Y + (0.7f * size.Y) || MathF.Abs(side) <= 0.25f * size.X)
                {
                    continue;
                }

                // La chaîne entière : hors sol, assez longue.
                var min = new Vector3(float.PositiveInfinity);
                var max = new Vector3(float.NegativeInfinity);
                for (int j = 0; j < boxes.Length; j++)
                {
                    if (chain[j] == chain[i])
                    {
                        min = Vector3.Min(min, boxes[j].Min);
                        max = Vector3.Max(max, boxes[j].Max);
                    }
                }

                Vector3 extent = max - min;
                bool grounded = !airborne && min.Y <= bottom + (0.02f * height);
                if (!grounded && MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) >= 0.35f * size.Y)
                {
                    if (side < 0f)
                    {
                        left = left < 0 || left == right ? chain[i] : left;
                    }
                    else
                    {
                        right = right < 0 || right == left ? chain[i] : right;
                    }
                }
            }

            // Deux bras sont deux chaînes : une seule pièce qui enjambe le tronc (toit, arceau) n'en fait qu'un.
            return left >= 0 && right >= 0 ? (left != right ? 2 : 1) : (left >= 0 || right >= 0 ? 1 : 0);
        }

        /// <summary>Composantes connexes des volumes hors tronc et tête qui montent au-dessus du bas du
        /// tronc (<paramref name="waist"/>) ; −1 pour les autres. Ce qui porte le tronc (jambes, socle,
        /// trépied, chenille, corps de cheval) n'est donc jamais relié aux bras.</summary>
        private static int[] Chains((Vector3 Min, Vector3 Max)[] boxes, int torso, int head, float waist, float link)
        {
            var root = new int[boxes.Length];
            for (int i = 0; i < root.Length; i++)
            {
                root[i] = i;
            }

            int Find(int i) => root[i] == i ? i : root[i] = Find(root[i]);
            bool Upper(int i) => i != torso && i != head && boxes[i].Max.Y > waist;
            for (int i = 0; i < boxes.Length; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (Upper(i) && Upper(j) && Touch(boxes[i], boxes[j], link))
                    {
                        root[Find(i)] = Find(j);
                    }
                }
            }

            var chain = new int[boxes.Length];
            for (int i = 0; i < chain.Length; i++)
            {
                chain[i] = Upper(i) ? Find(i) : -1;
            }

            return chain;
        }

        private static bool Touch((Vector3 Min, Vector3 Max) a, (Vector3 Min, Vector3 Max) b, float link)
        {
            return a.Min.X <= b.Max.X + link && b.Min.X <= a.Max.X + link
                && a.Min.Y <= b.Max.Y + link && b.Min.Y <= a.Max.Y + link
                && a.Min.Z <= b.Max.Z + link && b.Min.Z <= a.Max.Z + link;
        }

        /// <summary>Composantes connexes des empreintes au sol (rectangles x, z) des volumes posés.</summary>
        private static int CountPatches(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes, float floor, float link)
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
                if (boxes[i].Min.Y > floor)
                {
                    continue;
                }

                count++;
                for (int j = 0; j < i; j++)
                {
                    bool near = boxes[i].Min.X <= boxes[j].Max.X + link && boxes[j].Min.X <= boxes[i].Max.X + link
                        && boxes[i].Min.Z <= boxes[j].Max.Z + link && boxes[j].Min.Z <= boxes[i].Max.Z + link;
                    if (boxes[j].Min.Y <= floor && near && Find(i) != Find(j))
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
