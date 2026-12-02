using System;
using System.Collections.Generic;

namespace Game.Net.Match
{
    /// <summary>Message de <c>rtapi.Envelope</c> reconnu par <see cref="RealtimeEnvelope"/>.</summary>
    public enum RealtimeKind
    {
        /// <summary>Enveloppe vide (réponse à <c>match_leave</c>) ou message que ce client n'utilise pas.</summary>
        Other = 0,
        Error = 11,
        Match = 12,
        MatchData = 14,
        MatchPresenceEvent = 18,
    }

    /// <summary>Enveloppe reçue du socket temps réel, réduite à ce dont le match a besoin.</summary>
    public sealed class RealtimeMessage
    {
        public string Cid { get; internal set; } = string.Empty;

        public RealtimeKind Kind { get; internal set; }

        /// <summary><c>Match.match_id</c>, <c>MatchData.match_id</c> ou <c>MatchPresenceEvent.match_id</c>.</summary>
        public string MatchId { get; internal set; } = string.Empty;

        /// <summary><c>Match.self.user_id</c>.</summary>
        public string SelfUserId { get; internal set; } = string.Empty;

        /// <summary><c>Match.presences</c> ou <c>MatchPresenceEvent.joins</c>.</summary>
        public List<string> Joins { get; } = new List<string>();

        /// <summary><c>MatchPresenceEvent.leaves</c>.</summary>
        public List<string> Leaves { get; } = new List<string>();

        /// <summary><c>MatchData.presence.user_id</c>, vide quand le match autoritaire émet lui-même.</summary>
        public string SenderUserId { get; internal set; } = string.Empty;

        public long OpCode { get; internal set; }

        public byte[] Data { get; internal set; } = Array.Empty<byte>();

        /// <summary><c>Error.code</c> (<c>rtapi.Error.Code</c> : 4 match introuvable, 5 entrée refusée…).</summary>
        public int ErrorCode { get; internal set; }

        public string ErrorMessage { get; internal set; } = string.Empty;
    }

    /// <summary>
    /// Lecture des enveloppes reçues : voir RealtimeEnvelope.cs. <see cref="TryDecode"/> ne lève
    /// jamais : une enveloppe mal formée rend faux ; un autre message de l'enveloppe, ou un champ
    /// inconnu, est ignoré.
    /// <para>Plus permissif que Go (<c>proto.Unmarshal</c> de <c>rtapi.Envelope</c>, nakama-common
    /// v1.49.0), par construction : le contenu d'un champ que ce client ne lit pas (corps des autres
    /// messages du oneof, <c>Match.label</c>, <c>session_id</c>, <c>username</c> et <c>status</c> des
    /// présences, contexte d'une erreur) est sauté sans être décodé, donc sans contrôle de l'UTF-8 ni
    /// des sous-messages, là où Go refuse toute l'enveloppe. Comparaison différentielle jetable (non
    /// versionnée) sur 36 000 enveloppes mutées à partir de <c>RealtimeVectors</c> : 2 085 acceptées
    /// ici et refusées par Go (1 265 d'un autre message du oneof avec UTF-8 invalide, 403 d'un autre
    /// message mal formé, 279 UTF-8 invalide dans un champ sauté de Match, MatchData,
    /// MatchPresenceEvent ou Error, 138 sous-message sauté mal formé), aucune refusée ici et acceptée
    /// par Go. Sur les messages de match (<see cref="MatchCodec"/>), 44 400 entrées mutées : aucune
    /// différence d'acceptation, et les 11 264 acceptées par les deux donnent les mêmes valeurs
    /// (sous-message absent lu comme vide, rotation nulle lue comme l'identité).</para>
    /// </summary>
    public static partial class RealtimeEnvelope
    {
        private delegate bool FieldReader(ref ProtoReader r, int field, WireType type, RealtimeMessage m);

        /// <summary>Décode une enveloppe reçue. Faux, sans lever, si elle est mal formée.</summary>
        public static bool TryDecode(byte[] bytes, int count, out RealtimeMessage message)
        {
            message = null;
            if (bytes == null || count < 0 || count > bytes.Length)
            {
                return false;
            }

            var r = new ProtoReader(bytes, 0, count);
            var m = new RealtimeMessage();
            if (!Read(ref r, m, ReadEnvelope))
            {
                return false;
            }

            message = m;
            return true;
        }

        private static bool Read(ref ProtoReader r, RealtimeMessage m, FieldReader read)
        {
            while (!r.AtEnd)
            {
                if (!r.NextField(out int field, out WireType type) || !read(ref r, field, type, m))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool Nested(ref ProtoReader r, RealtimeMessage m, FieldReader read) =>
            r.Delimited(out ProtoReader inner) && Read(ref inner, m, read);

        /// <summary>Un champ du <c>oneof</c> remplace le précédent s'il est d'un autre type, comme en Go.</summary>
        private static bool Body(ref ProtoReader r, RealtimeMessage m, RealtimeKind kind, FieldReader read)
        {
            if (m.Kind != kind)
            {
                string cid = m.Cid;
                Clear(m);
                m.Cid = cid;
                m.Kind = kind;
            }

            return Nested(ref r, m, read);
        }

        private static void Clear(RealtimeMessage m)
        {
            m.MatchId = m.SelfUserId = m.SenderUserId = m.ErrorMessage = string.Empty;
            m.Joins.Clear();
            m.Leaves.Clear();
            m.OpCode = 0;
            m.ErrorCode = 0;
            m.Data = Array.Empty<byte>();
        }

        /// <summary>Champs du oneof <c>message</c> de <c>rtapi.Envelope</c> (nakama-common v1.49.0,
        /// <c>rtapi/realtime.proto</c> : <c>channel</c> = 2 à <c>party_update</c> = 51).</summary>
        private const int FirstOneofField = 2;
        private const int LastOneofField = 51;

        private static bool ReadEnvelope(ref ProtoReader r, int f, WireType t, RealtimeMessage m)
        {
            if (t != WireType.LengthDelimited)
            {
                return r.Skip(f, t);
            }

            switch (f)
            {
                case 1:
                    return Str(ref r, v => m.Cid = v);
                case (int)RealtimeKind.Error:
                    return Body(ref r, m, RealtimeKind.Error, ReadError);
                case (int)RealtimeKind.Match:
                    return Body(ref r, m, RealtimeKind.Match, ReadMatch);
                case (int)RealtimeKind.MatchData:
                    return Body(ref r, m, RealtimeKind.MatchData, ReadMatchData);
                case (int)RealtimeKind.MatchPresenceEvent:
                    return Body(ref r, m, RealtimeKind.MatchPresenceEvent, ReadPresenceEvent);
                case int other when other >= FirstOneofField && other <= LastOneofField:
                    // Un autre message du oneof « message » remplace le précédent, comme en Go.
                    if (m.Kind != RealtimeKind.Other)
                    {
                        Clear(m);
                        m.Kind = RealtimeKind.Other;
                    }

                    return r.Skip(f, t);
                default:
                    return r.Skip(f, t); // hors du oneof : champ inconnu, le message reste
            }
        }

        private static bool ReadError(ref ProtoReader r, int f, WireType t, RealtimeMessage m) => (f, t) switch
        {
            (1, WireType.Varint) => Varint(ref r, v => m.ErrorCode = unchecked((int)v)),
            (2, WireType.LengthDelimited) => Str(ref r, v => m.ErrorMessage = v),
            _ => r.Skip(f, t),
        };

        private static bool ReadMatch(ref ProtoReader r, int f, WireType t, RealtimeMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.MatchId = v),
            (5, WireType.LengthDelimited) => Presence(ref r, m.Joins.Add),
            (6, WireType.LengthDelimited) => Presence(ref r, v => m.SelfUserId = v, m.SelfUserId),
            _ => r.Skip(f, t),
        };

        private static bool ReadMatchData(ref ProtoReader r, int f, WireType t, RealtimeMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.MatchId = v),
            (2, WireType.LengthDelimited) => Presence(ref r, v => m.SenderUserId = v, m.SenderUserId),
            (3, WireType.Varint) => Varint(ref r, v => m.OpCode = unchecked((long)v)),
            (4, WireType.LengthDelimited) => r.Bytes(out byte[] data) && (m.Data = data) != null,
            _ => r.Skip(f, t),
        };

        private static bool ReadPresenceEvent(ref ProtoReader r, int f, WireType t, RealtimeMessage m) => (f, t) switch
        {
            (1, WireType.LengthDelimited) => Str(ref r, v => m.MatchId = v),
            (2, WireType.LengthDelimited) => Presence(ref r, m.Joins.Add),
            (3, WireType.LengthDelimited) => Presence(ref r, m.Leaves.Add),
            _ => r.Skip(f, t),
        };

        /// <summary><c>UserPresence.user_id</c> (champ 1) ; les autres champs sont ignorés.</summary>
        private static bool Presence(ref ProtoReader r, Action<string> set, string current = "")
        {
            if (!r.Delimited(out ProtoReader inner))
            {
                return false;
            }

            string userId = current;
            while (!inner.AtEnd)
            {
                if (!inner.NextField(out int f, out WireType t))
                {
                    return false;
                }

                bool ok = f == 1 && t == WireType.LengthDelimited ? inner.String(out userId) : inner.Skip(f, t);
                if (!ok)
                {
                    return false;
                }
            }

            set(userId);
            return true;
        }

        private static bool Str(ref ProtoReader r, Action<string> set)
        {
            if (!r.String(out string v))
            {
                return false;
            }

            set(v);
            return true;
        }

        private static bool Varint(ref ProtoReader r, Action<ulong> set)
        {
            if (!r.Varint(out ulong v))
            {
                return false;
            }

            set(v);
            return true;
        }
    }
}
