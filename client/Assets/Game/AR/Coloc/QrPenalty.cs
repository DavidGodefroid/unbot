using System;

namespace Game.AR.Coloc
{
    /// <summary>Pénalité d'une matrice de QR code, pour choisir le masque (ISO/IEC 18004, 7.8.3).</summary>
    public static class QrPenalty
    {
        /// <summary>Règles N1 (séries de 5 et plus), N2 (blocs 2 × 2), N3 (motif 1:1:3:1:1
        /// bordé de 4 modules clairs, l'extérieur compté clair), N4 (part de foncé).</summary>
        public static int Score(bool[,] m)
        {
            int n = m.GetLength(0);
            int penalty = 0, dark = 0;
            for (int line = 0; line < n; line++)
            {
                penalty += LinePenalty(m, line, true) + LinePenalty(m, line, false);
                for (int k = 0; k < n; k++)
                {
                    dark += m[line, k] ? 1 : 0;
                    if (line + 1 < n && k + 1 < n && m[line, k] == m[line + 1, k] && m[line, k] == m[line, k + 1] && m[line, k] == m[line + 1, k + 1])
                    {
                        penalty += 3;
                    }
                }
            }

            int total = n * n;
            return penalty + (10 * (Math.Abs((dark * 20) - (total * 10)) / total));
        }

        static readonly bool[] Finder = { true, false, true, true, true, false, true };

        static int LinePenalty(bool[,] m, int line, bool row)
        {
            int n = m.GetLength(0);
            bool At(int k) => k >= 0 && k < n && (row ? m[line, k] : m[k, line]);
            int penalty = 0, run = 0;
            for (int k = 0; k < n; k++)
            {
                run = k > 0 && At(k) == At(k - 1) ? run + 1 : 1;
                if (run == 5)
                {
                    penalty += 3;
                }
                else if (run > 5)
                {
                    penalty++;
                }
            }

            for (int k = -4; k + 7 <= n + 4; k++)
            {
                bool matches = true;
                for (int f = 0; f < 7 && matches; f++)
                {
                    matches = At(k + f) == Finder[f];
                }

                if (matches)
                {
                    bool lightBefore = !At(k - 1) && !At(k - 2) && !At(k - 3) && !At(k - 4);
                    bool lightAfter = !At(k + 7) && !At(k + 8) && !At(k + 9) && !At(k + 10);
                    penalty += (lightBefore ? 40 : 0) + (lightAfter ? 40 : 0);
                }
            }

            return penalty;
        }
    }
}
