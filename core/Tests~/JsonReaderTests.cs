using System;
using System.Globalization;
using System.Threading;
using Game.Core.Balance;
using Xunit;

namespace Game.Core.Tests
{
    public class JsonReaderTests
    {
        [Fact]
        public void Reads_literals()
        {
            Assert.Equal(JsonKind.Null, JsonReader.Parse("null").Kind);
            Assert.True(JsonReader.Parse("true").Boolean);
            Assert.False(JsonReader.Parse("false").Boolean);
        }

        [Theory]
        [InlineData("0", 0.0)]
        [InlineData("12", 12.0)]
        [InlineData("-7", -7.0)]
        [InlineData("-0", 0.0)]
        [InlineData("0.15", 0.15)]
        [InlineData("-2.5", -2.5)]
        [InlineData("1e3", 1000.0)]
        [InlineData("1E+3", 1000.0)]
        [InlineData("25e-1", 2.5)]
        [InlineData("-1.5e2", -150.0)]
        public void Reads_numbers(string json, double expected)
        {
            Assert.Equal(expected, JsonReader.Parse(json).Number);
        }

        [Fact]
        public void Reads_numbers_whatever_the_current_culture()
        {
            CultureInfo before = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("fr-FR");
            try
            {
                Assert.Equal(1.2, JsonReader.Parse("1.2").Number);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = before;
            }
        }

        [Theory]
        [InlineData("\"\"", "")]
        [InlineData("\"abc\"", "abc")]
        [InlineData("\"é ü 日本\"", "é ü 日本")]
        [InlineData("\"a\\\"b\"", "a\"b")]
        [InlineData("\"a\\\\b\"", "a\\b")]
        [InlineData("\"a\\/b\"", "a/b")]
        [InlineData("\"\\b\\f\\n\\r\\t\"", "\b\f\n\r\t")]
        [InlineData("\"\\u00e9\\u0041\"", "éA")]
        [InlineData("\"\\uD83D\\uDE00\"", "\uD83D\uDE00")]
        public void Reads_strings_and_escapes(string json, string expected)
        {
            Assert.Equal(expected, JsonReader.Parse(json).Text);
        }

        [Fact]
        public void Reads_nested_objects_and_arrays_with_whitespace()
        {
            JsonValue root = JsonReader.Parse(" \r\n\t{ \"a\" : [ 1 , { \"b\" : [ ] , \"c\" : { } } , null ] ,\n \"d\":\"x\" }\n ");

            Assert.Equal(JsonKind.Object, root.Kind);
            Assert.Equal(2, root.Members.Count);
            Assert.Equal("x", root.Members["d"].Text);
            JsonValue a = root.Members["a"];
            Assert.Equal(JsonKind.Array, a.Kind);
            Assert.Equal(3, a.Items.Count);
            Assert.Equal(1.0, a.Items[0].Number);
            Assert.Empty(a.Items[1].Members["b"].Items);
            Assert.Empty(a.Items[1].Members["c"].Members);
            Assert.Equal(JsonKind.Null, a.Items[2].Kind);
        }

        [Fact]
        public void Keys_are_case_sensitive()
        {
            JsonValue root = JsonReader.Parse("{\"a\":1,\"A\":2}");

            Assert.Equal(1.0, root.Members["a"].Number);
            Assert.Equal(2.0, root.Members["A"].Number);
        }

        [Fact]
        public void Accessor_of_the_wrong_kind_throws()
        {
            JsonValue number = JsonReader.Parse("1");
            JsonValue text = JsonReader.Parse("\"1\"");

            Assert.Throws<InvalidOperationException>(() => number.Text);
            Assert.Throws<InvalidOperationException>(() => number.Boolean);
            Assert.Throws<InvalidOperationException>(() => number.Items);
            Assert.Throws<InvalidOperationException>(() => number.Members);
            Assert.Throws<InvalidOperationException>(() => text.Number);
        }

        [Fact]
        public void Null_text_is_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => JsonReader.Parse(null!));
        }

        [Theory]
        [InlineData("", 1, 1)]
        [InlineData("   ", 1, 4)]
        [InlineData("{", 1, 2)]
        [InlineData("{\"a\":1", 1, 7)]
        [InlineData("{\"a\" 1}", 1, 6)]
        [InlineData("{\"a\":}", 1, 6)]
        [InlineData("{\"a\":1,}", 1, 8)]
        [InlineData("{a:1}", 1, 2)]
        [InlineData("{\"a\":1,\"a\":2}", 1, 8)]
        [InlineData("[1,]", 1, 4)]
        [InlineData("[1 2]", 1, 4)]
        [InlineData("[1", 1, 3)]
        [InlineData("1 2", 1, 3)]
        [InlineData("tru", 1, 1)]
        [InlineData("nul", 1, 1)]
        [InlineData("False", 1, 1)]
        [InlineData("'a'", 1, 1)]
        [InlineData("01", 1, 2)]
        [InlineData("-", 1, 2)]
        [InlineData("+1", 1, 1)]
        [InlineData("1.", 1, 3)]
        [InlineData(".5", 1, 1)]
        [InlineData("1e", 1, 3)]
        [InlineData("1e+", 1, 4)]
        [InlineData("\"abc", 1, 5)]
        [InlineData("\"a\\", 1, 4)]
        [InlineData("\"a\\x\"", 1, 4)]
        [InlineData("\"\\u12\"", 1, 3)]
        [InlineData("\"\\u12G4\"", 1, 3)]
        [InlineData("\"a\nb\"", 1, 3)]
        [InlineData("{\n  \"a\": 1,\n  \"b\": ?\n}", 3, 8)]
        public void Malformed_json_reports_line_and_column(string json, int line, int column)
        {
            FormatException e = Assert.Throws<FormatException>(() => JsonReader.Parse(json));

            Assert.Contains($"(ligne {line}, colonne {column})", e.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Nesting_is_limited()
        {
            Assert.Equal(JsonKind.Array, JsonReader.Parse(new string('[', 64) + new string(']', 64)).Kind);
            FormatException e = Assert.Throws<FormatException>(() => JsonReader.Parse(new string('[', 65) + new string(']', 65)));

            Assert.Contains("imbrication", e.Message, StringComparison.Ordinal);
        }
    }
}
