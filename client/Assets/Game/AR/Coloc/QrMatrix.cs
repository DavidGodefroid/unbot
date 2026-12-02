using System;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Placement des modules d'un QR code (ISO/IEC 18004, section 7.7 à 7.9) : motifs de
    /// repérage, de synchronisation et d'alignement, module foncé, informations de format et
    /// de version, puis données en zigzag et masque. Lignes de haut en bas, colonnes de
    /// gauche à droite. Niveau de correction M seulement.
    /// </summary>
    public sealed class QrMatrix
    {
        // Centres des motifs d'alignement (ISO/IEC 18004, annexe E).
        static readonly int[][] Alignment =
        {
            Array.Empty<int>(), Array.Empty<int>(), new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 },
            new[] { 6, 34 }, new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 },
        };

        readonly int _version;
        readonly int _size;
        readonly bool[,] _function;

        /// <param name="version">Version, de 1 à 10.</param>
        public QrMatrix(int version)
        {
            if (version < 1 || version >= Alignment.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(version), "Version hors de 1 à 10.");
            }

            _version = version;
            _size = 17 + (4 * version);
            Modules = new bool[_size, _size];
            _function = new bool[_size, _size];
        }

        public bool[,] Modules { get; }

        public void DrawFunctionPatterns()
        {
            for (int i = 0; i < _size; i++)
            {
                Set(6, i, i % 2 == 0);
                Set(i, 6, i % 2 == 0);
            }

            DrawFinder(3, 3);
            DrawFinder(3, _size - 4);
            DrawFinder(_size - 4, 3);
            int[] centres = Alignment[_version];
            int last = centres.Length - 1;
            for (int i = 0; i < centres.Length; i++)
            {
                for (int j = 0; j < centres.Length; j++)
                {
                    bool corner = (i == 0 && j == 0) || (i == 0 && j == last) || (i == last && j == 0);
                    if (!corner)
                    {
                        DrawAlignment(centres[i], centres[j]);
                    }
                }
            }

            DrawFormat(0); // Réserve les modules ; réécrit après le choix du masque.
            DrawVersion();
        }

        /// <summary>Format : niveau M (bits 00) et masque, BCH (15, 5), XOR 0x5412.</summary>
        public void DrawFormat(int mask)
        {
            int data = mask; // Niveau M : 00.
            int rem = data;
            for (int i = 0; i < 10; i++)
            {
                rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            }

            int bits = ((data << 10) | rem) ^ 0x5412;
            for (int i = 0; i <= 5; i++)
            {
                Set(i, 8, Bit(bits, i));
            }

            Set(7, 8, Bit(bits, 6));
            Set(8, 8, Bit(bits, 7));
            Set(8, 7, Bit(bits, 8));
            for (int i = 9; i < 15; i++)
            {
                Set(8, 14 - i, Bit(bits, i));
            }

            for (int i = 0; i < 8; i++)
            {
                Set(8, _size - 1 - i, Bit(bits, i));
            }

            for (int i = 8; i < 15; i++)
            {
                Set(_size - 15 + i, 8, Bit(bits, i));
            }

            Set(_size - 8, 8, true); // Module toujours foncé.
        }

        /// <summary>Format calculé seul, pour les tests : 15 bits, bit 14 en tête.</summary>
        public static int FormatBits(int mask)
        {
            int rem = mask;
            for (int i = 0; i < 10; i++)
            {
                rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            }

            return ((mask << 10) | rem) ^ 0x5412;
        }

        /// <summary>Version (7 et plus) : BCH (18, 6), deux copies.</summary>
        public static int VersionBits(int version)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            }

            return (version << 12) | rem;
        }

        public void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = _size - 1; right >= 1; right -= 2)
            {
                if (right == 6)
                {
                    right = 5; // La colonne de synchronisation verticale est sautée.
                }

                for (int vert = 0; vert < _size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int column = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int row = upward ? _size - 1 - vert : vert;
                        if (!_function[row, column] && i < data.Length * 8)
                        {
                            Modules[row, column] = Bit(data[i >> 3], 7 - (i & 7));
                            i++;
                        }
                    }
                }
            }
        }

        public void ApplyMask(int mask)
        {
            for (int r = 0; r < _size; r++)
            {
                for (int c = 0; c < _size; c++)
                {
                    if (!_function[r, c] && MaskBit(mask, r, c))
                    {
                        Modules[r, c] = !Modules[r, c];
                    }
                }
            }
        }

        public static bool MaskBit(int mask, int r, int c)
        {
            switch (mask)
            {
                case 0: return (r + c) % 2 == 0;
                case 1: return r % 2 == 0;
                case 2: return c % 3 == 0;
                case 3: return (r + c) % 3 == 0;
                case 4: return ((r / 2) + (c / 3)) % 2 == 0;
                case 5: return ((r * c) % 2) + ((r * c) % 3) == 0;
                case 6: return (((r * c) % 2) + ((r * c) % 3)) % 2 == 0;
                case 7: return (((r + c) % 2) + ((r * c) % 3)) % 2 == 0;
                default: throw new ArgumentOutOfRangeException(nameof(mask));
            }
        }

        void DrawVersion()
        {
            if (_version < 7)
            {
                return;
            }

            int bits = VersionBits(_version);
            for (int i = 0; i < 18; i++)
            {
                bool bit = Bit(bits, i);
                int a = _size - 11 + (i % 3);
                int b = i / 3;
                Set(b, a, bit);
                Set(a, b, bit);
            }
        }

        void DrawFinder(int row, int column)
        {
            for (int dr = -4; dr <= 4; dr++)
            {
                for (int dc = -4; dc <= 4; dc++)
                {
                    int r = row + dr, c = column + dc;
                    int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    if (r >= 0 && r < _size && c >= 0 && c < _size)
                    {
                        Set(r, c, dist != 2 && dist != 4);
                    }
                }
            }
        }

        void DrawAlignment(int row, int column)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    Set(row + dr, column + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
                }
            }
        }

        void Set(int row, int column, bool dark)
        {
            Modules[row, column] = dark;
            _function[row, column] = true;
        }

        static bool Bit(int value, int index)
        {
            return ((value >> index) & 1) != 0;
        }
    }
}
