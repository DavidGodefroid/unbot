using System;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Enveloppes <c>rtapi.Envelope</c> du socket Protobuf (ADR 0010, point 1), contre les octets de Go (RealtimeVectors.g.cs).</summary>
    public sealed class RealtimeEnvelopeTests
    {
        private const string M = RealtimeVectors.MatchId;

        [Test]
        public void RequestsAreTheBytesGoWrites()
        {
            Assert.AreEqual(RealtimeVectors.Join, HexBytes.Hex(RealtimeEnvelope.MatchJoin("1", M)));
            Assert.AreEqual(RealtimeVectors.Leave, HexBytes.Hex(RealtimeEnvelope.MatchLeave("12", M)));
            byte[] state = Convert.FromBase64String("CAESAwgBAg==");
            Assert.AreEqual(RealtimeVectors.SendState, HexBytes.Hex(RealtimeEnvelope.MatchDataSend(M, 20, state, false)));
            Assert.AreEqual(RealtimeVectors.SendReliable, HexBytes.Hex(RealtimeEnvelope.MatchDataSend(M, 4, new byte[] { 0xff, 0 }, true)));
            Assert.AreEqual(RealtimeVectors.SendEmpty, HexBytes.Hex(RealtimeEnvelope.MatchDataSend(M, 11, Array.Empty<byte>(), false)));
        }

        [Test]
        public void SendEnvelopeCostsWhatAdr0010Measured()
        {
            // ADR 0010 : MatchDataSend, reliable faux, identifiant de 43 caractères : charge + 49 (charge vide)
            // à + 53 octets. Ici un identifiant de 39 caractères (nœud « u1 ») : 4 de moins.
            int Overhead(int payload) => RealtimeEnvelope.MatchDataSend(M, 20, new byte[payload], false).Length - payload;
            Assert.AreEqual(49 - 4, Overhead(0));
            Assert.AreEqual(53 - 4, Overhead(128), "deux octets de longueur dans l'enveloppe et dans le champ");
        }
    }
}
