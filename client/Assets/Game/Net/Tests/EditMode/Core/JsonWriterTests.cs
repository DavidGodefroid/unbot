using System;
using System.Globalization;
using System.Threading;
using Game.Net.Json;
using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class JsonWriterTests
    {
        [Test]
        public void WritesObjectsArraysAndCommas()
        {
            string json = new JsonWriter()
                .BeginObject()
                .Name("a").Value(1L)
                .Name("b").BeginArray().Value("x").Value(true).BeginObject().EndObject().BeginArray().EndArray().EndArray()
                .Name("c").BeginObject().Name("d").Value(false).Name("e").Value((string)null).EndObject()
                .EndObject()
                .ToString();

            Assert.AreEqual("{\"a\":1,\"b\":[\"x\",true,{},[]],\"c\":{\"d\":false,\"e\":null}}", json);
        }

        [Test]
        public void EscapesStringsSoThatTheParserReadsThemBack()
        {
            const string Text = "a\"b\\c\n\r\t\u0001 \u00e9 \u2028 \ud83d\ude00";

            string json = new JsonWriter().Value(Text).ToString();

            Assert.AreEqual(Text, JsonValue.Parse(json).AsString());
            StringAssert.Contains("\\u0001", json);
            StringAssert.Contains("\\u000a", json);
        }

        [Test]
        public void WritesNumbersWithInvariantCulture()
        {
            CultureInfo before = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("fr-FR");
            try
            {
                Assert.AreEqual("[34.5,0.1,1.4,-2]", new JsonWriter().BeginArray().Value(34.5f).Value(0.1f).Value(1.4).Value(-2L).EndArray().ToString());
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = before;
            }
        }

        [Test]
        public void WritesSixtyFourBitIntegersExactly()
        {
            Assert.AreEqual("[9223372036854775807,18446744073709551615]", new JsonWriter().BeginArray().Value(long.MaxValue).Value(ulong.MaxValue).EndArray().ToString());
        }

        [Test]
        public void FloatsSurviveARoundTrip()
        {
            foreach (float value in new[] { 0f, 34.5f, 0.1f, 1f / 3f, 123456.79f, float.MaxValue, float.Epsilon })
            {
                string json = new JsonWriter().Value(value).ToString();

                Assert.AreEqual(value, (float)JsonValue.Parse(json).AsDouble(), json);
            }
        }

        [Test]
        public void RejectsNonFiniteNumbers()
        {
            Assert.Throws<ArgumentException>(() => new JsonWriter().Value(float.NaN));
            Assert.Throws<ArgumentException>(() => new JsonWriter().Value(double.PositiveInfinity));
        }
    }
}
