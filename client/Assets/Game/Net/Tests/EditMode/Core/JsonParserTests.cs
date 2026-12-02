using System.Globalization;
using System.Threading;
using Game.Net.Json;
using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class JsonParserTests
    {
        [Test]
        public void ReadsEveryKindOfValue()
        {
            JsonValue doc = JsonValue.Parse(" { \"s\": \"a\\\"b\\\\c\\n\\u00e9\\/\", \"t\": true, \"f\": false, \"n\": null,\n\t\"i\": -12, \"d\": 1.5e2, \"a\": [1, [2], {}], \"o\": { \"x\": 0 } } ");

            Assert.AreEqual(JsonKind.Map, doc.Kind);
            Assert.AreEqual("a\"b\\c\né/", doc.Get("s").AsString());
            Assert.IsTrue(doc.Get("t").AsBool());
            Assert.IsFalse(doc.Get("f").AsBool());
            Assert.AreEqual(-12, doc.Get("i").AsInt());
            Assert.AreEqual(150.0, doc.Get("d").AsDouble());
            Assert.AreEqual(3, doc.Get("a").AsArray().Count);
            Assert.AreEqual(2L, doc.Get("a").AsArray()[1].AsArray()[0].AsLong());
            Assert.AreEqual(0, doc.Get("o").Get("x").AsInt());
            Assert.AreEqual(0, JsonValue.Parse("[]").AsArray().Count);
        }

        [Test]
        public void NullFieldCountsAsAbsent()
        {
            JsonValue doc = JsonValue.Parse("{\"n\":null}");

            Assert.IsFalse(doc.TryGet("n", out _));
            Assert.IsFalse(doc.TryGet("missing", out _));
            JsonFormatException error = Assert.Throws<JsonFormatException>(() => doc.Get("missing"));
            StringAssert.Contains("missing", error.Message);
        }

        [Test]
        public void FieldNamesAreCaseSensitive()
        {
            JsonValue doc = JsonValue.Parse("{\"Seed\":1,\"seed\":2}");

            Assert.AreEqual(2, doc.Get("seed").AsInt());
            Assert.IsFalse(doc.TryGet("SEED", out _));
        }

        [Test]
        public void RepeatedKeyKeepsLastValue()
        {
            Assert.AreEqual(2, JsonValue.Parse("{\"a\":1,\"a\":2}").Get("a").AsInt());
        }

        // 2^63 − 1 n'est pas représentable en double : 9223372036854775807 y devient 9223372036854775808.
        [TestCase("9223372036854775807", 9223372036854775807L)]
        [TestCase("9007199254740993", 9007199254740993L)]
        [TestCase("-9223372036854775808", long.MinValue)]
        [TestCase("0", 0L)]
        public void ReadsSixtyFourBitIntegersExactly(string text, long expected)
        {
            Assert.AreEqual(expected, JsonValue.Parse(text).AsLong());
        }

        [TestCase("9223372036854775808")]
        [TestCase("1.0")]
        [TestCase("1e3")]
        [TestCase("\"12\"")]
        public void RejectsWhatIsNotASixtyFourBitInteger(string text)
        {
            JsonValue value = JsonValue.Parse(text);

            Assert.Throws<JsonFormatException>(() => value.AsLong());
        }

        [Test]
        public void RejectsIntegerOutOfIntRange()
        {
            Assert.Throws<JsonFormatException>(() => JsonValue.Parse("2147483648").AsInt());
        }

        [Test]
        public void ReadsNumbersWithInvariantCulture()
        {
            CultureInfo before = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("fr-FR");
            try
            {
                Assert.AreEqual(1.4, JsonValue.Parse("1.4").AsDouble());
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = before;
            }
        }

        [Test]
        public void WrongTypeGivesAClearError()
        {
            JsonValue doc = JsonValue.Parse("{\"a\":\"x\"}");

            JsonFormatException error = Assert.Throws<JsonFormatException>(() => doc.Get("a").AsLong());
            StringAssert.Contains("Number", error.Message);
            Assert.Throws<JsonFormatException>(() => doc.Get("a").AsBool());
            Assert.Throws<JsonFormatException>(() => doc.Get("a").AsArray());
            Assert.Throws<JsonFormatException>(() => doc.Get("a").Get("b"));
            Assert.Throws<JsonFormatException>(() => JsonValue.Parse("1").AsString());
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("{")]
        [TestCase("{\"a\":1,}")]
        [TestCase("[1,]")]
        [TestCase("[1 2]")]
        [TestCase("{\"a\" 1}")]
        [TestCase("{a:1}")]
        [TestCase("{'a':1}")]
        [TestCase("01")]
        [TestCase("-")]
        [TestCase("1.")]
        [TestCase(".5")]
        [TestCase("1e")]
        [TestCase("+1")]
        [TestCase("NaN")]
        [TestCase("tru")]
        [TestCase("nul")]
        [TestCase("\"abc")]
        [TestCase("\"a\\x\"")]
        [TestCase("\"a\\u12G4\"")]
        [TestCase("\"a\tb\"")]
        [TestCase("{} {}")]
        [TestCase("1 // commentaire")]
        public void RejectsMalformedDocuments(string text)
        {
            Assert.Throws<JsonFormatException>(() => JsonValue.Parse(text));
        }

        [Test]
        public void RejectsNullTextAndBottomlessNesting()
        {
            Assert.Throws<JsonFormatException>(() => JsonValue.Parse(null));
            Assert.Throws<JsonFormatException>(() => JsonValue.Parse(new string('[', 100) + new string(']', 100)));
            Assert.AreEqual(JsonKind.Array, JsonValue.Parse(new string('[', 60) + new string(']', 60)).Kind);
        }
    }
}
