using System;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Contenu du QR code : identifiant de match et jeton d'entrée.</summary>
    public sealed class QrPayloadTests
    {
        // Forme d'un identifiant de match Nakama (UUID, point, nom du nœud), docs/rpc.md : « id.nakama ».
        const string MatchId = "0b5b1c8e-3f9a-4d2e-9c71-5a2b8e4f6d10.nakama";

        [Test]
        public void ValuesRoundTrip()
        {
            string text = new QrPayload(MatchId, "opaque").Encode();
            Assert.AreEqual("unbot://squad/1/" + MatchId + "/opaque", text);
            Assert.AreEqual(QrPayloadStatus.Valid, QrPayload.TryDecode(text, out QrPayload back));
            Assert.AreEqual(MatchId, back.MatchId);
            Assert.AreEqual("opaque", back.JoinToken);
        }

        [Test]
        public void ReservedCharactersAreEscapedAndRestored()
        {
            // Jeton en base64 classique : « + », « / » et « = » sont encodés.
            const string token = "a+b/c=d%e";
            string text = new QrPayload("m/1", token).Encode();
            Assert.AreEqual("unbot://squad/1/m%2F1/a%2Bb%2Fc%3Dd%25e", text);
            Assert.AreEqual(QrPayloadStatus.Valid, QrPayload.TryDecode(text, out QrPayload back));
            Assert.AreEqual("m/1", back.MatchId);
            Assert.AreEqual(token, back.JoinToken);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("https://example.org/squad/1/a/b")]
        [TestCase("UNBOT://squad/1/a/b")]
        [TestCase("WIFI:S:home;T:WPA;P:secret;;")]
        public void ForeignContentIsIgnored(string text)
        {
            Assert.AreEqual(QrPayloadStatus.Foreign, QrPayload.TryDecode(text, out QrPayload payload));
            Assert.IsNull(payload.MatchId);
        }

        [TestCase("unbot://squad/2/a/b")]
        [TestCase("unbot://squad/10/a/b/c")]
        public void LaterVersionsAreRecognisedButNotRead(string text)
        {
            Assert.AreEqual(QrPayloadStatus.UnsupportedVersion, QrPayload.TryDecode(text, out _));
        }

        [TestCase("unbot://squad/")]
        [TestCase("unbot://squad/x/a/b")]
        [TestCase("unbot://squad/1/a")]
        [TestCase("unbot://squad/1/a/b/c")]
        [TestCase("unbot://squad/1//b")]
        [TestCase("unbot://squad/1/a/")]
        [TestCase("unbot://squad/1/a/b%2")]
        [TestCase("unbot://squad/1/a/b%zz")]
        [TestCase("unbot://squad/1/a/b%2f")]
        [TestCase("unbot://squad/1/a/%41")]
        [TestCase("unbot://squad/1/a/%0A")]
        [TestCase("unbot://squad/1/a/b c")]
        [TestCase("unbot://squad/1/a/é")]
        public void MalformedContentIsRefused(string text)
        {
            Assert.AreEqual(QrPayloadStatus.Malformed, QrPayload.TryDecode(text, out QrPayload payload));
            Assert.IsNull(payload.JoinToken);
        }

        [Test]
        public void LengthsAreBounded()
        {
            string id64 = new string('m', QrPayload.MaxMatchIdLength);
            string token128 = new string('t', QrPayload.MaxTokenLength);
            string longest = new QrPayload(id64, token128).Encode();
            Assert.AreEqual(QrPayloadStatus.Valid, QrPayload.TryDecode(longest, out _));
            Assert.LessOrEqual(longest.Length, QrPayload.MaxEncodedLength);

            Assert.Throws<ArgumentException>(() => new QrPayload(id64 + "m", "t").Encode());
            Assert.Throws<ArgumentException>(() => new QrPayload("m", token128 + "t").Encode());
            Assert.Throws<ArgumentException>(() => new QrPayload("m", new string('+', 70)).Encode(), "210 caractères une fois encodé");
            Assert.Throws<ArgumentException>(() => new QrPayload("m", string.Empty).Encode());
            Assert.Throws<ArgumentException>(() => new QrPayload(null, "t").Encode());
            Assert.Throws<ArgumentException>(() => new QrPayload("m", "jetoné").Encode());

            Assert.AreEqual(QrPayloadStatus.Malformed, QrPayload.TryDecode("unbot://squad/1/" + id64 + "m/t", out _));
            Assert.AreEqual(QrPayloadStatus.Malformed, QrPayload.TryDecode("unbot://squad/1/m/" + new string('t', 196), out _));
        }
    }
}
