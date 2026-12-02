using System;
using System.Security.Cryptography;
using System.Text;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Encodeur QR code, niveau M, mode octet, versions 1 à 10. Vecteurs de référence :
    /// <list type="bullet">
    /// <item>table des capacités de l'ISO/IEC 18004 ;</item>
    /// <item>matrices complètes : comparées une à une, pour les 8 masques et cinq contenus de
    /// la version 1 à la version 10, à celles de la bibliothèque Python <c>qrcode</c> 8.2
    /// (même version, même masque), et toutes relues par le décodeur <c>zxing-cpp</c> 3.2.0,
    /// hors du dépôt, lors de l'écriture de ce lot. Les empreintes SHA-256 ci-dessous figent
    /// ces matrices.</item>
    /// </list>
    /// </summary>
    public sealed class QrEncoderTests
    {
        const string Id = "0b5b1c8e-3f9a-4d2e-9c71-5a2b8e4f6d10.nakama";

        static string Rows(QrCode code)
        {
            var sb = new StringBuilder();
            for (int r = 0; r < code.Size; r++)
            {
                if (r > 0)
                {
                    sb.Append('/');
                }

                for (int c = 0; c < code.Size; c++)
                {
                    sb.Append(code[r, c] ? '1' : '0');
                }
            }

            return sb.ToString();
        }

        static string Sha256(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.ASCII.GetBytes(text));
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        [Test]
        public void ByteCapacitiesMatchTheStandardTable()
        {
            int[] expected = { 14, 26, 42, 62, 84, 106, 122, 152, 180, 213 };
            for (int v = 1; v <= 10; v++)
            {
                Assert.AreEqual(expected[v - 1], QrEncoder.ByteCapacity(v), "version " + v);
            }
        }

        [TestCase(14, 1)]
        [TestCase(15, 2)]
        [TestCase(122, 7)]
        [TestCase(213, 10)]
        public void SmallestVersionThatHoldsTheContentIsChosen(int length, int version)
        {
            QrCode code = QrEncoder.Encode(new byte[length]);
            Assert.AreEqual(version, code.Version);
            Assert.AreEqual(17 + (4 * version), code.Size);
        }

        [Test]
        public void ContentLongerThanVersionTenIsRefused()
        {
            Assert.Throws<ArgumentException>(() => QrEncoder.Encode(new byte[214]));
            Assert.Throws<ArgumentException>(() => QrEncoder.Encode(null));
            Assert.Throws<ArgumentException>(() => QrEncoder.Encode(new byte[1], 8));
        }

        [Test]
        public void VersionOneMatrixMatchesTheReference()
        {
            string[] expected =
            {
                "111111100000101111111", "100000101101101000001", "101110100110101011101", "101110100011001011101",
                "101110101100101011101", "100000100100101000001", "111111101010101111111", "000000000001100000000",
                "101010100011000010010", "011011000110001000111", "010110110100100010011", "011001010110001000000",
                "001000100000101010011", "000000001001010101001", "111111100101011100011", "100000100111110110000",
                "101110101011011100011", "101110100110001100110", "101110101110100011001", "100000100100001100010",
                "111111101110101111011",
            };
            QrCode code = QrEncoder.Encode(Encoding.ASCII.GetBytes("unbot"), 0);
            Assert.AreEqual(0, code.Mask);
            Assert.AreEqual(string.Join("/", expected), Rows(code));
        }

        [TestCase("unbot", 1, 4, "c718e2c6909cff92dcfac563ec1ac455ff5ac19fea590af10597a7ba8bb1b0f1")]
        [TestCase("unbot://squad/1/m/t", 2, 4, "9ac15d8abcc5dfb8f02e20b1d97bc2fd960889fd13344ea6e31a49baae02141c")]
        [TestCase("unbot://squad/1/" + Id + "/opaque", 5, 4, "f8d0dff8daebe88607911997d4e58b71809b46ff3d094db88b9416a074cfb315")]
        [TestCase("unbot://squad/1/" + Id + "/tttttttttttttttttttttttttttttttttttttttttttttttttttttttttttt", 7, 2, "90944ff7e5b778a1b7a346bcbf32deaca31f82c51cbed5bef8bd3ceb113e0e02")]
        public void MatricesMatchTheReferenceDigests(string text, int version, int mask, string sha256)
        {
            QrCode code = QrEncoder.Encode(Encoding.ASCII.GetBytes(text));
            Assert.AreEqual(version, code.Version);
            Assert.AreEqual(mask, code.Mask);
            Assert.AreEqual(sha256, Sha256(Rows(code)));
        }

        [Test]
        public void LongestPayloadGivesTheReferenceVersionTenMatrix()
        {
            // 213 octets, la capacité de la version 10 : plus long que tout contenu de QrPayload.
            string text = QrPayload.Prefix + "1/" + new string('m', 64) + "/" + new string('t', 128);
            QrCode code = QrEncoder.Encode(Encoding.ASCII.GetBytes(text));
            Assert.AreEqual(10, code.Version);
            Assert.AreEqual("5f60212259f868babcf1b238fa358321afa2f90d6501f3d75a144bb5c0c054d4", Sha256(Rows(code)));
        }

        [Test]
        public void ChosenMaskHasTheLowestPenalty()
        {
            byte[] data = Encoding.ASCII.GetBytes("unbot://squad/1/" + Id + "/opaque");
            QrCode chosen = QrEncoder.Encode(data);
            for (int m = 0; m < 8; m++)
            {
                Assert.LessOrEqual(QrPenalty.Score(chosen.CopyModules()), QrPenalty.Score(QrEncoder.Encode(data, m).CopyModules()), "masque " + m);
            }
        }
    }
}
