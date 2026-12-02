using System;
using System.Collections.Generic;

namespace Game.AR.Coloc
{
    /// <summary>Matrice d'un QR code : <c>true</c> pour un module foncé. Sans zone blanche.</summary>
    public sealed class QrCode
    {
        readonly bool[,] _modules;

        internal QrCode(int version, int mask, bool[,] modules)
        {
            Version = version;
            Mask = mask;
            _modules = modules;
        }

        public int Version { get; }

        /// <summary>Masque appliqué, de 0 à 7.</summary>
        public int Mask { get; }

        /// <summary>Côté en modules : 17 + 4 × version.</summary>
        public int Size => _modules.GetLength(0);

        public bool this[int row, int column] => _modules[row, column];

        /// <summary>Copie des modules, [ligne, colonne].</summary>
        public bool[,] CopyModules() => (bool[,])_modules.Clone();
    }

    /// <summary>
    /// Encodeur QR code minimal (ISO/IEC 18004) : mode octet, niveau de correction M,
    /// versions 1 à 10. Aucune bibliothèque QR n'est dans le projet : celui-ci suffit au contenu
    /// de <see cref="QrPayload"/> (113 octets au plus, version 7). La lecture du code ne passe pas par ici
    /// mais par le suivi d'images d'AR Foundation.
    /// </summary>
    public static class QrEncoder
    {
        public const int MaxVersion = 10;

        // Niveau M, versions 1 à 10 (ISO/IEC 18004, table 9) : octets de correction par bloc,
        // blocs courts, octets de données d'un bloc court, blocs longs (un octet de plus).
        static readonly int[] EcPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        static readonly int[] ShortBlocks = { 0, 1, 1, 1, 2, 2, 4, 4, 2, 3, 4 };
        static readonly int[] ShortData = { 0, 16, 28, 44, 32, 43, 27, 31, 38, 36, 43 };
        static readonly int[] LongBlocks = { 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 1 };

        /// <summary>Octets de données d'une version au niveau M.</summary>
        public static int DataCodewords(int version)
        {
            return (ShortBlocks[version] * ShortData[version]) + (LongBlocks[version] * (ShortData[version] + 1));
        }

        /// <summary>Octets que peut porter une version en mode octet, au niveau M.</summary>
        public static int ByteCapacity(int version)
        {
            int countBits = version < 10 ? 8 : 16;
            return ((DataCodewords(version) * 8) - 4 - countBits) / 8;
        }

        /// <summary>QR code de la plus petite version qui contient <paramref name="data"/>.</summary>
        /// <param name="data">Octets à encoder.</param>
        /// <param name="mask">Masque imposé (0 à 7), ou -1 pour celui de moindre pénalité.</param>
        /// <exception cref="ArgumentException">Contenu trop long pour la version 10.</exception>
        public static QrCode Encode(byte[] data, int mask = -1)
        {
            if (data == null || mask < -1 || mask > 7)
            {
                throw new ArgumentException("Contenu absent ou masque hors de -1 à 7.");
            }

            int version = 1;
            while (version <= MaxVersion && ByteCapacity(version) < data.Length)
            {
                version++;
            }

            if (version > MaxVersion)
            {
                throw new ArgumentException("Contenu de " + data.Length + " octets : plus que la version 10 (" + ByteCapacity(MaxVersion) + ").");
            }

            byte[] codewords = Interleave(version, Pad(version, data));
            var matrix = new QrMatrix(version);
            matrix.DrawFunctionPatterns();
            matrix.DrawCodewords(codewords);
            int best = mask;
            if (mask < 0)
            {
                int bestPenalty = int.MaxValue;
                for (int m = 0; m < 8; m++)
                {
                    matrix.ApplyMask(m);
                    matrix.DrawFormat(m);
                    int penalty = QrPenalty.Score(matrix.Modules);
                    if (penalty < bestPenalty)
                    {
                        best = m;
                        bestPenalty = penalty;
                    }

                    matrix.ApplyMask(m); // Le masque est un XOR : le réappliquer l'annule.
                }
            }

            matrix.ApplyMask(best);
            matrix.DrawFormat(best);
            return new QrCode(version, best, matrix.Modules);
        }

        /// <summary>Mode octet, longueur, données, terminateur, octets de bourrage.</summary>
        static byte[] Pad(int version, byte[] data)
        {
            var bits = new List<bool>();
            void Append(int value, int count)
            {
                for (int i = count - 1; i >= 0; i--)
                {
                    bits.Add(((value >> i) & 1) != 0);
                }
            }

            Append(0b0100, 4);
            Append(data.Length, version < 10 ? 8 : 16);
            foreach (byte b in data)
            {
                Append(b, 8);
            }

            int capacityBits = DataCodewords(version) * 8;
            Append(0, Math.Min(4, capacityBits - bits.Count));
            Append(0, (8 - (bits.Count % 8)) % 8);
            var result = new byte[DataCodewords(version)];
            for (int i = 0; i < bits.Count; i++)
            {
                if (bits[i])
                {
                    result[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
            }

            for (int i = bits.Count / 8, k = 0; i < result.Length; i++, k++)
            {
                result[i] = (byte)(k % 2 == 0 ? 0xEC : 0x11);
            }

            return result;
        }

        /// <summary>Découpe en blocs, ajoute la correction et entrelace (ISO/IEC 18004, 7.6).</summary>
        static byte[] Interleave(int version, byte[] data)
        {
            int blocks = ShortBlocks[version] + LongBlocks[version];
            int ec = EcPerBlock[version];
            var dataBlocks = new byte[blocks][];
            var ecBlocks = new byte[blocks][];
            int offset = 0;
            for (int b = 0; b < blocks; b++)
            {
                int length = ShortData[version] + (b < ShortBlocks[version] ? 0 : 1);
                dataBlocks[b] = new byte[length];
                Array.Copy(data, offset, dataBlocks[b], 0, length);
                offset += length;
                ecBlocks[b] = QrReedSolomon.Remainder(dataBlocks[b], ec);
            }

            var result = new List<byte>(data.Length + (blocks * ec));
            for (int i = 0; i <= ShortData[version]; i++)
            {
                for (int b = 0; b < blocks; b++)
                {
                    if (i < dataBlocks[b].Length)
                    {
                        result.Add(dataBlocks[b][i]);
                    }
                }
            }

            for (int i = 0; i < ec; i++)
            {
                for (int b = 0; b < blocks; b++)
                {
                    result.Add(ecBlocks[b][i]);
                }
            }

            return result.ToArray();
        }
    }
}
