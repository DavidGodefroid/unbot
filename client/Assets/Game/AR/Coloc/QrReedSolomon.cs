using System;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Codes correcteurs de Reed-Solomon du QR code (ISO/IEC 18004) : corps GF(256) de
    /// polynôme 0x11D, générateur de racines α^0 à α^(n-1).
    /// </summary>
    public static class QrReedSolomon
    {
        /// <summary>Octets de correction de <paramref name="data"/>, de longueur <paramref name="ecLength"/>.</summary>
        public static byte[] Remainder(byte[] data, int ecLength)
        {
            if (data == null || ecLength < 1 || ecLength > 255)
            {
                throw new ArgumentOutOfRangeException(nameof(ecLength), "Longueur de correction hors de 1 à 255.");
            }

            byte[] divisor = Generator(ecLength);
            var result = new byte[ecLength];
            foreach (byte b in data)
            {
                int factor = b ^ result[0];
                Array.Copy(result, 1, result, 0, ecLength - 1);
                result[ecLength - 1] = 0;
                for (int i = 0; i < ecLength; i++)
                {
                    result[i] ^= Multiply(divisor[i], factor);
                }
            }

            return result;
        }

        /// <summary>Coefficients du générateur de degré <paramref name="degree"/>, du plus haut
        /// degré au plus bas, sans le coefficient dominant (qui vaut 1).</summary>
        static byte[] Generator(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = Multiply(result[j], root);
                    if (j + 1 < degree)
                    {
                        result[j] ^= result[j + 1];
                    }
                }

                root = Multiply(root, 0x02);
            }

            return result;
        }

        /// <summary>Produit dans GF(256), polynôme 0x11D.</summary>
        public static byte Multiply(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }

            return (byte)z;
        }
    }
}
