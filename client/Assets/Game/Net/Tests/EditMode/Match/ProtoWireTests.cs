using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Format binaire Protobuf, sans message : varints, réels, chaînes, champs inconnus.</summary>
    public sealed class ProtoWireTests
    {
        [TestCase(0UL, "")]
        [TestCase(1UL, "0801")]
        [TestCase(127UL, "087f")]
        [TestCase(128UL, "088001")]
        [TestCase(300UL, "08ac02")]
        [TestCase(ulong.MaxValue, "08ffffffffffffffffff01")]
        public void VarintsRoundTrip(ulong value, string hex)
        {
            var w = new ProtoWriter();
            w.UInt(1, value);
            byte[] bytes = w.ToArray();
            Assert.AreEqual(hex, HexBytes.Hex(bytes));

            var r = new ProtoReader(bytes, 0, bytes.Length);
            if (value == 0)
            {
                Assert.IsTrue(r.AtEnd, "un zéro n'est pas écrit");
                return;
            }

            Assert.IsTrue(r.NextField(out int field, out WireType type));
            Assert.AreEqual(1, field);
            Assert.AreEqual(WireType.Varint, type);
            Assert.IsTrue(r.Varint(out ulong read));
            Assert.AreEqual(value, read);
            Assert.IsTrue(r.AtEnd);
        }

        [Test]
        public void NegativeZeroIsWrittenAndZeroIsNot()
        {
            var w = new ProtoWriter();
            w.Float(1, 0f);
            Assert.AreEqual(0, w.Length);
            w.Float(1, -0f);
            Assert.AreEqual("0d00000080", HexBytes.Hex(w.ToArray()));
        }

        [Test]
        public void EmptyStringIsNotWrittenButEmptyMessageIs()
        {
            var w = new ProtoWriter();
            w.String(1, string.Empty);
            w.String(1, null);
            Assert.AreEqual(0, w.Length);
            w.Message(2, 0, (inner, _) => { });
            Assert.AreEqual("1200", HexBytes.Hex(w.ToArray()));
        }

        [Test]
        public void BufferGrowsForLongStrings()
        {
            var w = new ProtoWriter();
            string text = new string('é', 1000);
            w.String(3, text);
            byte[] bytes = w.ToArray();
            Assert.AreEqual(1 + 2 + 2000, bytes.Length);

            var r = new ProtoReader(bytes, 0, bytes.Length);
            Assert.IsTrue(r.NextField(out _, out _));
            Assert.IsTrue(r.String(out string read));
            Assert.AreEqual(text, read);
        }

        [TestCase("81", 0, false, Description = "bit de continuation sans octet suivant")]
        [TestCase("01020304050607", 1, false)]
        [TestCase("0102030405060708", 1, true)]
        [TestCase("010203", 5, false)]
        [TestCase("01020304", 5, true)]
        [TestCase("0300", 2, false)]
        [TestCase("02abcd", 2, true)]
        [TestCase("00", 3, false, Description = "groupe")]
        [TestCase("00", 7, false)]
        public void SkipNeverReadsPastTheEnd(string hex, int type, bool expected)
        {
            byte[] bytes = HexBytes.FromHex(hex);
            var r = new ProtoReader(bytes, 0, bytes.Length);
            Assert.AreEqual(expected, r.Skip((WireType)type));
            if (expected)
            {
                Assert.IsTrue(r.AtEnd);
            }
        }

        [Test]
        public void NestedReaderStopsAtItsOwnEnd()
        {
            byte[] bytes = HexBytes.FromHex("0a020801" + "1003");
            var r = new ProtoReader(bytes, 0, bytes.Length);
            Assert.IsTrue(r.NextField(out _, out _));
            Assert.IsTrue(r.Delimited(out ProtoReader inner));
            Assert.IsTrue(inner.NextField(out int field, out _));
            Assert.AreEqual(1, field);
            Assert.IsTrue(inner.Varint(out ulong value));
            Assert.AreEqual(1UL, value);
            Assert.IsTrue(inner.AtEnd);
            Assert.IsFalse(r.AtEnd);
        }
    }
}
