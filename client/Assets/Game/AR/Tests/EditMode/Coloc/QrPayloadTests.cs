using System;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Contenu du QR code : identifiant de match et jeton d'entrée (ADR 0011).</summary>
    public sealed class QrPayloadTests
    {
        // Forme d'un identifiant de match Nakama : UUID, point, nom du nœud (server/docker-compose.yml : unbot1).
        const string MatchId = "0b5b1c8e-3f9a-4d2e-9c71-5a2b8e4f6d10.unbot1";

        // 32 octets aléatoires en base64url sans remplissage : 43 caractères.
        const string Token = "q3Zx-0_9aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456_-";

        [Test]
        public void ValuesRoundTrip()
        {
            Assert.AreEqual(43, Token.Length);
            string text = new QrPayload(MatchId, Token).Encode();
            Assert.AreEqual("unbot://squad/1/" + MatchId + "/" + Token, text);
            Assert.AreEqual(QrPayloadStatus.Valid, QrPayload.TryDecode(text, out QrPayload back));
            Assert.AreEqual(QrPayloadKind.Join, back.Kind);
            Assert.AreEqual(MatchId, back.MatchId);
            Assert.AreEqual(Token, back.JoinToken);
        }

        [Test]
        public void LongestAdmittedValuesEncodeWithoutError()
        {
            // Avant l'ADR 0011, un jeton base64 de 70 caractères admis levait à l'encodage.
            string id = "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF." + new string('n', QrPayload.MaxNodeNameLength);
            Assert.IsTrue(QrPayload.TryDecode(new QrPayload(id, Token).Encode(), out QrPayload back) == QrPayloadStatus.Valid);
            Assert.AreEqual(QrPayload.MaxEncodedLength, new QrPayload(id, Token).Encode().Length);
            Assert.IsTrue(new QrPayload(id, Token).TryCreateCode(out QrCode code));
            Assert.LessOrEqual(code.Version, 7);
            Assert.AreEqual(id, back.MatchId);
        }

        [Test]
        public void ResyncCarriesNoTokenAndIsNeverAJoin()
        {
            string text = QrPayload.Resync(MatchId).Encode();
            Assert.AreEqual("unbot://squad/1/" + MatchId + "/resync", text);
            Assert.AreEqual(QrPayloadStatus.Valid, QrPayload.TryDecode(text, out QrPayload back));
            Assert.AreEqual(QrPayloadKind.Resync, back.Kind);
            Assert.IsNull(back.JoinToken);

            // « resync » est un base64url valide : il est réservé, jamais un jeton.
            Assert.IsFalse(QrPayload.IsValidJoinToken("resync"));
            Assert.IsFalse(new QrPayload(MatchId, "resync").TryEncode(out _));
            Assert.IsTrue(QrPayload.IsValidJoinToken("resynd"));
        }

        [Test]
        public void TheCodeAlwaysUsesMaskZero()
        {
            Assert.IsTrue(new QrPayload(MatchId, Token).TryCreateCode(out QrCode join));
            Assert.IsTrue(QrPayload.Resync(MatchId).TryCreateCode(out QrCode resync));
            Assert.AreEqual(0, join.Mask);
            Assert.AreEqual(0, resync.Mask);
            Assert.IsFalse(new QrPayload("m", Token).TryCreateCode(out QrCode none));
            Assert.IsNull(none);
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
        [TestCase("unbot://squad/1/a/b")]
        [TestCase("unbot://squad/1/" + MatchId)]
        [TestCase("unbot://squad/1/" + MatchId + "/b/c")]
        [TestCase("unbot://squad/1//b")]
        [TestCase("unbot://squad/1/" + MatchId + "/")]
        [TestCase("unbot://squad/1/" + MatchId + "/a%2Bb")]
        [TestCase("unbot://squad/1/" + MatchId + "/a+b")]
        [TestCase("unbot://squad/1/" + MatchId + "/ab=")]
        [TestCase("unbot://squad/1/" + MatchId + "/b c")]
        [TestCase("unbot://squad/1/" + MatchId + "/é")]
        [TestCase("unbot://squad/1/0b5b1c8e-3f9a-4d2e-9c71-5a2b8e4f6d10./t")]
        [TestCase("unbot://squad/1/0b5b1c8e-3f9a-4d2e-9c71-5a2b8e4f6d1g.n/t")]
        [TestCase("unbot://squad/1/0b5b1c8e3f9a-4d2e-9c71-5a2b8e4f6d10a.n/t")]
        [TestCase("unbot://squad/1/0b5b1c8e-3f9a-4d2e-9c71-5a2b8e4f6d10.n%41/t")]
        public void MalformedContentIsRefused(string text)
        {
            Assert.AreEqual(QrPayloadStatus.Malformed, QrPayload.TryDecode(text, out QrPayload payload));
            Assert.IsNull(payload.JoinToken);
        }

        [Test]
        public void ValuesOutsideTheAdmittedFormAreRefused()
        {
            string node17 = MatchId.Substring(0, 37) + new string('n', 17);
            Assert.IsFalse(QrPayload.IsValidMatchId(node17));
            Assert.IsFalse(QrPayload.IsValidMatchId("m"));
            Assert.IsFalse(QrPayload.IsValidMatchId(null));
            Assert.IsFalse(QrPayload.IsValidJoinToken(Token + "a"));
            Assert.IsFalse(QrPayload.IsValidJoinToken(string.Empty));
            Assert.IsFalse(QrPayload.IsValidJoinToken(null));

            Assert.Throws<ArgumentException>(() => new QrPayload(node17, Token).Encode());
            Assert.Throws<ArgumentException>(() => new QrPayload(MatchId, Token + "a").Encode());
            Assert.Throws<ArgumentException>(() => new QrPayload(MatchId, "a+b/c").Encode());
            Assert.Throws<ArgumentException>(() => default(QrPayload).Encode());
            Assert.Throws<ArgumentException>(() => QrPayload.Resync("m").Encode());

            Assert.AreEqual(QrPayloadStatus.Malformed, QrPayload.TryDecode("unbot://squad/1/" + node17 + "/t", out _));
            Assert.AreEqual(QrPayloadStatus.Malformed, QrPayload.TryDecode("unbot://squad/1/" + MatchId + "/" + Token + "a", out _));
        }
    }
}
