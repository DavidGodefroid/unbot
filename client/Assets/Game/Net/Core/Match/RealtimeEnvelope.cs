using System;

namespace Game.Net.Match
{
    /// <summary>
    /// Codage des seuls messages de <c>rtapi.Envelope</c> (nakama-common v1.49.0,
    /// <c>rtapi/realtime.proto</c>) dont le match a besoin (ADR 0010, point 1) : <c>cid</c> (1),
    /// <c>error</c> (11), <c>match</c> (12), <c>match_data</c> (14), <c>match_data_send</c> (15),
    /// <c>match_join</c> (16), <c>match_leave</c> (17), <c>match_presence_event</c> (18).
    /// Octets identiques à ceux de Go (tests contre <c>buf convert</c>). Écriture ici, lecture
    /// dans RealtimeEnvelope.Read.cs.
    /// </summary>
    public static partial class RealtimeEnvelope
    {
        public static byte[] MatchJoin(string cid, string matchId) =>
            Envelope(cid, 16, w => w.String(1, matchId));

        public static byte[] MatchLeave(string cid, string matchId) =>
            Envelope(cid, 17, w => w.String(1, matchId));

        /// <summary><c>MatchDataSend</c> à tout le match (sans présences). <paramref name="reliable"/> n'a pas
        /// d'effet sur une WebSocket (ADR 0010) : les états partent à faux, ce qui économise 2 octets.</summary>
        public static byte[] MatchDataSend(string matchId, long opCode, byte[] data, bool reliable) =>
            Envelope(string.Empty, 15, w =>
            {
                w.String(1, matchId);
                w.Int(2, opCode);
                w.Bytes(3, data);
                w.Bool(5, reliable);
            });

        private static byte[] Envelope(string cid, int field, Action<ProtoWriter> write)
        {
            var w = new ProtoWriter();
            w.String(1, cid);
            w.Message(field, write, (inner, body) => body(inner));
            return w.ToArray();
        }
    }
}
