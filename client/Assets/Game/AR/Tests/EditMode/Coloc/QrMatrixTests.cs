using System;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Briques de l'encodeur QR code. Vecteurs : tables de l'ISO/IEC 18004 (informations de
    /// format et de version, recalculées aussi par la bibliothèque Python <c>qrcode</c> 8.2) ;
    /// exemple « HELLO WORLD » en version 1-M du tutoriel de Thonky
    /// (thonky.com/qr-code-tutorial), repris par de nombreux encodeurs.
    /// </summary>
    public sealed class QrMatrixTests
    {
        [Test]
        public void ReedSolomonMatchesTheHelloWorldExample()
        {
            byte[] data = { 32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17 };
            byte[] expected = { 196, 35, 39, 119, 235, 215, 231, 226, 93, 23 };
            CollectionAssert.AreEqual(expected, QrReedSolomon.Remainder(data, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => QrReedSolomon.Remainder(data, 0));
        }

        [TestCase(0, "101010000010010")]
        [TestCase(1, "101000100100101")]
        [TestCase(2, "101111001111100")]
        [TestCase(3, "101101101001011")]
        [TestCase(4, "100010111111001")]
        [TestCase(5, "100000011001110")]
        [TestCase(6, "100111110010111")]
        [TestCase(7, "100101010100000")]
        public void FormatInformationMatchesTheStandardTable(int mask, string bits)
        {
            Assert.AreEqual(Convert.ToInt32(bits, 2), QrMatrix.FormatBits(mask));
        }

        [TestCase(7, "000111110010010100")]
        [TestCase(8, "001000010110111100")]
        [TestCase(9, "001001101010011001")]
        [TestCase(10, "001010010011010011")]
        public void VersionInformationMatchesTheStandardTable(int version, string bits)
        {
            Assert.AreEqual(Convert.ToInt32(bits, 2), QrMatrix.VersionBits(version));
        }

        [Test]
        public void FunctionPatternsAreDrawn()
        {
            var matrix = new QrMatrix(7);
            matrix.DrawFunctionPatterns();
            bool[,] m = matrix.Modules;
            int n = m.GetLength(0);
            Assert.AreEqual(45, n);
            foreach ((int r, int c) in new[] { (0, 0), (0, n - 7), (n - 7, 0) })
            {
                // Motif de repérage : bord foncé, anneau clair, carré central foncé.
                Assert.IsTrue(m[r, c] && m[r + 6, c + 6] && m[r + 3, c + 3]);
                Assert.IsFalse(m[r + 1, c + 1] || m[r + 5, c + 3]);
            }

            for (int i = 8; i < n - 8; i++)
            {
                Assert.AreEqual(i % 2 == 0, m[6, i], "synchronisation horizontale");
                Assert.AreEqual(i % 2 == 0, m[i, 6], "synchronisation verticale");
            }

            Assert.IsTrue(m[n - 8, 8], "module foncé");
            Assert.IsTrue(m[22, 22] && !m[21, 22] && m[20, 22], "motif d'alignement central");
            Assert.Throws<ArgumentOutOfRangeException>(() => new QrMatrix(11));
            Assert.Throws<ArgumentOutOfRangeException>(() => new QrMatrix(0));
        }
    }
}
