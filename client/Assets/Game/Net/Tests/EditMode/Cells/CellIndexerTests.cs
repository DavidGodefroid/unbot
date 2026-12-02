using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class CellIndexerTests
    {
        [TestCase("891f1d48a37ffff", true)]
        [TestCase("890326233abffff", true)]
        [TestCase("891F1D48A37FFFF", false)]
        [TestCase("881f1d48a37ffff", false)]
        [TestCase("891f1d48a37fff", false)]
        [TestCase("891f1d48a37fffff", false)]
        [TestCase("891f1d48a37fffg", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void RecognisesTheShapeOfACell(string cell, bool expected)
        {
            Assert.AreEqual(expected, CellIndex.IsWellFormed(cell));
        }

        [Test]
        public void EveryVectorIsAWellFormedCell()
        {
            Assert.GreaterOrEqual(H3Vectors.Lines.Length, 200);
            foreach (string line in H3Vectors.Lines)
            {
                Assert.IsTrue(CellIndex.IsWellFormed(line.Split(',')[2]), line);
            }
        }

        [Test]
        public void FallbackGivesNoCellAndSaysOnceThatH3IsMissing()
        {
            var notices = new List<string>();
            var indexer = new NoCellIndexer(notice =>
            {
                lock (notices)
                {
                    notices.Add(notice);
                }
            });

            CollectionAssert.IsEmpty(notices, "rien n'est journalisé avant le premier appel");
            Parallel.For(0, 200, i => Assert.AreEqual(string.Empty, indexer.CellOf(48.8566 + (i * 0.001), 2.3522)));

            CollectionAssert.AreEqual(new[] { NoCellIndexer.MissingLibraryNotice }, notices);
            StringAssert.DoesNotContain("48", notices[0], "aucune coordonnée dans le journal");
            Assert.AreEqual(string.Empty, new NoCellIndexer(null).CellOf(0d, 0d), "sans journal, rien ne casse");
        }

        [Test]
        public void WithoutACellTheRequestsCarryNone()
        {
            // Le projet de bibliothèque est compilé sans UNBOT_H3 : la fabrique rend le repli.
            ICellIndexer indexer = CellIndexers.Create(null);
            string cell = indexer.CellOf(48.8566, 2.3522);

            Assert.IsInstanceOf<NoCellIndexer>(indexer);
            StringAssert.DoesNotContain("cell", RpcCodec.Encode(new EncounterRequest { Cell = cell, PlayableAreaM2 = 20f }), "cellule omise : menace 2 côté serveur");
            StringAssert.DoesNotContain("cell", RpcCodec.EncodeCreateSquad(cell));
        }

#if UNBOT_H3
        /// <summary>Test croisé de docs/versions.md (points 4 et 5) : la bibliothèque C# (portage de
        /// H3 4.5.0) et h3-go v4.6.0 doivent donner la même cellule pour chaque point.</summary>
        [Test]
        public void LibraryAgreesWithH3GoOnEveryVector()
        {
            var indexer = new H3CellIndexer();
            var differences = new List<string>();
            foreach (string line in H3Vectors.Lines)
            {
                string[] parts = line.Split(',');
                double latitude = double.Parse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture);
                double longitude = double.Parse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture);
                string cell = indexer.CellOf(latitude, longitude);
                if (cell != parts[2])
                {
                    differences.Add(line + " -> " + cell);
                }
            }

            Assert.IsEmpty(differences, differences.Count + " écart(s) sur " + H3Vectors.Lines.Length + " : " + string.Join(" ; ", differences));
        }

        [TestCase(double.NaN, 0d)]
        [TestCase(0d, double.NaN)]
        [TestCase(double.PositiveInfinity, 0d)]
        [TestCase(90.0001, 0d)]
        [TestCase(-91d, 0d)]
        [TestCase(0d, 180.0001)]
        [TestCase(0d, -181d)]
        public void PointOffTheGlobeGivesNoCell(double latitude, double longitude)
        {
            Assert.AreEqual(string.Empty, new H3CellIndexer().CellOf(latitude, longitude));
        }

        [Test]
        public void NearbyPointsShareACellAndDistantOnesDoNot()
        {
            var indexer = new H3CellIndexer();

            // Une cellule de résolution 9 fait environ 170 m de côté.
            Assert.AreEqual(indexer.CellOf(48.8566, 2.3522), indexer.CellOf(48.85661, 2.35221));
            Assert.AreNotEqual(indexer.CellOf(48.8566, 2.3522), indexer.CellOf(48.8666, 2.3522));
        }
#endif
    }
}
