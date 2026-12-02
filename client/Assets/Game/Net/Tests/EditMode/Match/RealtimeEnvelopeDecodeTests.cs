using System;
using System.Linq;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Lecture des enveloppes reçues du socket Protobuf (ADR 0010, point 1), produites par Go (RealtimeVectors.g.cs).</summary>
    public sealed class RealtimeEnvelopeDecodeTests
    {
        private const string M = RealtimeVectors.MatchId;

        [Test]
        public void MatchReplyGivesSelfAndOthers()
        {
            RealtimeMessage m = Decode(RealtimeVectors.Match);
            Assert.AreEqual(RealtimeKind.Match, m.Kind);
            Assert.AreEqual("1", m.Cid);
            Assert.AreEqual(M, m.MatchId);
            Assert.AreEqual(RealtimeVectors.UserA, m.SelfUserId);
            CollectionAssert.AreEqual(new[] { RealtimeVectors.UserB }, m.Joins);
        }

        [Test]
        public void MatchDataFromTheServerHasNoSender()
        {
            RealtimeMessage m = Decode(RealtimeVectors.ServerData);
            Assert.AreEqual(RealtimeKind.MatchData, m.Kind);
            Assert.AreEqual(string.Empty, m.Cid);
            Assert.AreEqual(M, m.MatchId);
            Assert.AreEqual(string.Empty, m.SenderUserId);
            Assert.AreEqual(17L, m.OpCode);
            CollectionAssert.AreEqual(Convert.FromBase64String("CAESAwgBAg=="), m.Data);

            RealtimeMessage peer = Decode(RealtimeVectors.PeerData);
            Assert.AreEqual(RealtimeVectors.UserB, peer.SenderUserId);
            Assert.AreEqual(1L, peer.OpCode);
            CollectionAssert.AreEqual(new byte[] { 1 }, peer.Data);
        }

        [Test]
        public void PresenceEventListsJoinsAndLeaves()
        {
            RealtimeMessage m = Decode(RealtimeVectors.Presence);
            Assert.AreEqual(RealtimeKind.MatchPresenceEvent, m.Kind);
            Assert.AreEqual(M, m.MatchId);
            CollectionAssert.AreEqual(new[] { RealtimeVectors.UserB }, m.Joins);
            CollectionAssert.AreEqual(new[] { RealtimeVectors.UserA, RealtimeVectors.UserB }, m.Leaves);
        }

        [Test]
        public void ErrorKeepsCodeMessageAndCid()
        {
            RealtimeMessage m = Decode(RealtimeVectors.Error);
            Assert.AreEqual(RealtimeKind.Error, m.Kind);
            Assert.AreEqual("3", m.Cid);
            Assert.AreEqual(4, m.ErrorCode, "MATCH_NOT_FOUND");
            Assert.AreEqual("Match not found", m.ErrorMessage);
        }

        [Test]
        public void EmptyAndUnusedEnvelopesAreOther()
        {
            RealtimeMessage ack = Decode(RealtimeVectors.LeaveAck);
            Assert.AreEqual(RealtimeKind.Other, ack.Kind);
            Assert.AreEqual("12", ack.Cid, "réponse à match_leave : la seule information est le cid");
            Assert.AreEqual(RealtimeKind.Other, Decode(RealtimeVectors.Pong).Kind);
        }

        [Test]
        public void AnotherOneofFieldReplacesThePreviousLikeGo()
        {
            RealtimeMessage m = Decode(RealtimeVectors.Error + RealtimeVectors.ServerData);
            Assert.AreEqual(RealtimeKind.MatchData, m.Kind);
            Assert.AreEqual("3", m.Cid, "le cid n'est pas dans le oneof");
            Assert.AreEqual(0, m.ErrorCode);
            Assert.AreEqual(string.Empty, m.ErrorMessage);

            RealtimeMessage other = Decode(RealtimeVectors.Presence + RealtimeVectors.Pong);
            Assert.AreEqual(RealtimeKind.Other, other.Kind);
            Assert.IsEmpty(other.Joins);
            Assert.AreEqual(string.Empty, other.MatchId);
        }

        [Test]
        public void SameOneofFieldTwiceIsMerged()
        {
            // Deuxième « match » dont le self n'a qu'un session_id : le user_id du premier reste (fusion de Go).
            string second = "62" + "2e" + "0a27" + HexBytes.Hex(System.Text.Encoding.ASCII.GetBytes(M)) + "3203120178";
            RealtimeMessage m = Decode(RealtimeVectors.Match + second);
            Assert.AreEqual(RealtimeVectors.UserA, m.SelfUserId);
            CollectionAssert.AreEqual(new[] { RealtimeVectors.UserB }, m.Joins);
        }

        [Test]
        public void TruncatedEnvelopesAreRejectedWithoutThrowing()
        {
            byte[] bytes = HexBytes.FromHex(RealtimeVectors.Match);
            for (int count = 1; count < bytes.Length; count++)
            {
                // Coupée juste après le cid (3 octets) : une enveloppe complète, sans message.
                Assert.AreEqual(count == 3, RealtimeEnvelope.TryDecode(bytes, count, out RealtimeMessage m), "coupée à " + count);
                Assert.AreEqual(count == 3, m != null);
            }

            Assert.IsTrue(RealtimeEnvelope.TryDecode(bytes, bytes.Length, out _));
            Assert.IsFalse(RealtimeEnvelope.TryDecode(bytes, bytes.Length + 1, out _));
            Assert.IsFalse(RealtimeEnvelope.TryDecode(null, 0, out _));
            Assert.IsFalse(RealtimeEnvelope.TryDecode(bytes, -1, out _));
        }

        [Test]
        public void InvalidUtf8AndWrongWireTypesAreHandled()
        {
            Assert.IsFalse(RealtimeEnvelope.TryDecode(HexBytes.FromHex("0a01ff"), 3, out _), "cid en UTF-8 invalide");
            Assert.IsFalse(RealtimeEnvelope.TryDecode(HexBytes.FromHex("72030a01ff"), 5, out _), "match_id invalide");
            // Un champ de l'enveloppe d'un autre type que délimité est sauté, comme un champ inconnu de Go.
            Assert.IsTrue(RealtimeEnvelope.TryDecode(HexBytes.FromHex("7001"), 2, out RealtimeMessage m));
            Assert.AreEqual(RealtimeKind.Other, m.Kind);
            // op_code d'un autre type de fil (fixed32) : sauté.
            Assert.IsTrue(RealtimeEnvelope.TryDecode(HexBytes.FromHex("72081d010000000a0161"), 10, out m));
            Assert.AreEqual(0L, m.OpCode);
            Assert.AreEqual("a", m.MatchId);
        }

        [Test]
        public void EveryRandomInputIsDecodedOrRejectedWithoutThrowing()
        {
            var random = new Random(10);
            byte[] valid = HexBytes.FromHex(RealtimeVectors.PeerData);
            for (int i = 0; i < 5000; i++)
            {
                byte[] noisy = valid.ToArray();
                noisy[random.Next(noisy.Length)] = (byte)random.Next(256);
                Assert.DoesNotThrow(() => RealtimeEnvelope.TryDecode(noisy, noisy.Length, out _));
            }
        }

        [Test]
        public void UnknownFieldOutsideTheOneofKeepsTheMessage()
        {
            // Champ 60, hors du oneof « message » de rtapi.Envelope (2 à 51 dans nakama-common v1.49.0) :
            // Go le garde comme champ inconnu, le MatchData reste.
            RealtimeMessage m = Decode(RealtimeVectors.ServerData + "e2030101");
            Assert.AreEqual(RealtimeKind.MatchData, m.Kind);
            Assert.AreEqual(17L, m.OpCode);

            // Champ 30 (stream_data), dans le oneof : il remplace le MatchData, comme en Go.
            Assert.AreEqual(RealtimeKind.Other, Decode(RealtimeVectors.ServerData + "f20100").Kind);
        }

        private static RealtimeMessage Decode(string hex)
        {
            byte[] bytes = HexBytes.FromHex(hex);
            Assert.IsTrue(RealtimeEnvelope.TryDecode(bytes, bytes.Length, out RealtimeMessage m));
            return m;
        }
    }
}
