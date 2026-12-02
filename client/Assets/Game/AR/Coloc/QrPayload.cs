using System;
using System.Text;

namespace Game.AR.Coloc
{
    /// <summary>Verdict de <see cref="QrPayload.TryDecode"/>.</summary>
    public enum QrPayloadStatus
    {
        Valid = 0,

        /// <summary>Contenu d'un autre QR code (préfixe inconnu) : ignoré sans erreur.</summary>
        Foreign = 1,

        /// <summary>Contenu d'Unbot d'une version que ce client ne lit pas.</summary>
        UnsupportedVersion = 2,

        /// <summary>Contenu d'Unbot mal formé, trop long ou hors des caractères permis.</summary>
        Malformed = 3,
    }

    /// <summary>Usage d'un code d'escouade (ADR 0011, points 2 et 6).</summary>
    public enum QrPayloadKind
    {
        /// <summary>Entrée d'un nouveau joueur : porte un jeton, à passer à <c>rpc_join_squad</c>.</summary>
        Join = 0,

        /// <summary>Resynchronisation d'un membre déjà connecté : aucun jeton, et JAMAIS d'appel à
        /// <c>rpc_join_squad</c>. Un joueur hors de ce match l'ignore.</summary>
        Resync = 1,
    }

    /// <summary>
    /// Contenu du QR code de l'escouade (section 5, étape 2 ; ADR 0011) : le lien
    /// <c>unbot://squad/1/&lt;match_id&gt;/&lt;join_token&gt;</c>, ou
    /// <c>unbot://squad/1/&lt;match_id&gt;/resync</c> pour resynchroniser.
    /// <list type="bullet">
    /// <item><c>match_id</c> a la forme Nakama : UUID canonique, point, nom du nœud (1 à 16
    /// caractères pour Nakama 3.42.0, <c>server/config.go</c> ; restreints ici à
    /// <c>A-Z a-z 0-9 . _ ~ -</c> pour rester dans un chemin d'URL sans échappement).</item>
    /// <item><c>join_token</c> est en base64url sans remplissage, 43 caractères au plus
    /// (ADR 0011, point 2, et <c>docs/rpc.md</c>). Le mot <c>resync</c> lui est interdit.</item>
    /// <item>Toute valeur admise s'écrit sans échappement : au plus
    /// <see cref="MaxEncodedLength"/> caractères, version 7 du QR code au niveau M.</item>
    /// <item>Le motif est toujours dessiné avec le masque <see cref="QrMask"/> (ADR 0011, point
    /// 1) : l'hôte et le nouveau joueur produisent le même motif, quelle que soit la version de
    /// l'appli.</item>
    /// </list>
    /// </summary>
    public readonly struct QrPayload
    {
        public const string Prefix = "unbot://squad/";
        public const int Version = 1;
        public const string ResyncSegment = "resync";
        public const int UuidLength = 36;
        public const int MaxNodeNameLength = 16;
        public const int MaxMatchIdLength = UuidLength + 1 + MaxNodeNameLength;
        public const int MaxTokenLength = 43;
        public const int MaxEncodedLength = 16 + MaxMatchIdLength + 1 + MaxTokenLength;

        /// <summary>Masque QR imposé (ADR 0011, point 1).</summary>
        public const int QrMask = 0;

        /// <summary>Code d'entrée d'un nouveau joueur. Les valeurs sont vérifiées à l'encodage.</summary>
        public QrPayload(string matchId, string joinToken)
            : this(QrPayloadKind.Join, matchId, joinToken)
        {
        }

        QrPayload(QrPayloadKind kind, string matchId, string joinToken)
        {
            Kind = kind;
            MatchId = matchId;
            JoinToken = joinToken;
        }

        public QrPayloadKind Kind { get; }

        public string MatchId { get; }

        /// <summary>Jeton d'entrée ; <c>null</c> pour <see cref="QrPayloadKind.Resync"/>.</summary>
        public string JoinToken { get; }

        /// <summary>Code de resynchronisation, sans jeton (ADR 0011, point 6).</summary>
        public static QrPayload Resync(string matchId) => new QrPayload(QrPayloadKind.Resync, matchId, null);

        /// <summary>Texte du QR code. Faux si une valeur n'a pas la forme admise.</summary>
        public bool TryEncode(out string text)
        {
            text = null;
            bool tokenOk = Kind == QrPayloadKind.Resync ? JoinToken == null : IsValidJoinToken(JoinToken);
            if (!IsValidMatchId(MatchId) || !tokenOk)
            {
                return false;
            }

            text = Prefix + Version + "/" + MatchId + "/" + (Kind == QrPayloadKind.Resync ? ResyncSegment : JoinToken);
            return true;
        }

        /// <summary>Texte du QR code.</summary>
        /// <exception cref="ArgumentException">Identifiant ou jeton hors de la forme admise.</exception>
        public string Encode()
        {
            if (!TryEncode(out string text))
            {
                throw new ArgumentException("Identifiant de match ou jeton d'entrée hors de la forme admise (ADR 0011).");
            }

            return text;
        }

        /// <summary>Motif du QR code, masque <see cref="QrMask"/>. Faux comme <see cref="TryEncode"/>.</summary>
        public bool TryCreateCode(out QrCode code)
        {
            code = TryEncode(out string text) ? QrEncoder.Encode(Encoding.ASCII.GetBytes(text), QrMask) : null;
            return code != null;
        }

        /// <summary>Lit un contenu de QR code. Ne lève jamais d'exception.</summary>
        public static QrPayloadStatus TryDecode(string text, out QrPayload payload)
        {
            payload = default;
            if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return QrPayloadStatus.Foreign;
            }

            string[] parts = text.Substring(Prefix.Length).Split('/');
            if (parts[0] != Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                return IsDigits(parts[0]) ? QrPayloadStatus.UnsupportedVersion : QrPayloadStatus.Malformed;
            }

            if (text.Length > MaxEncodedLength || parts.Length != 3 || !IsValidMatchId(parts[1]))
            {
                return QrPayloadStatus.Malformed;
            }

            if (parts[2] == ResyncSegment)
            {
                payload = Resync(parts[1]);
                return QrPayloadStatus.Valid;
            }

            if (!IsValidJoinToken(parts[2]))
            {
                return QrPayloadStatus.Malformed;
            }

            payload = new QrPayload(parts[1], parts[2]);
            return QrPayloadStatus.Valid;
        }

        /// <summary>UUID canonique (8-4-4-4-12 chiffres hexadécimaux), point, nom de nœud.</summary>
        public static bool IsValidMatchId(string value)
        {
            if (value == null || value.Length <= UuidLength + 1 || value.Length > MaxMatchIdLength || value[UuidLength] != '.')
            {
                return false;
            }

            for (int i = 0; i < UuidLength; i++)
            {
                char c = value[i];
                bool dash = i == 8 || i == 13 || i == 18 || i == 23;
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (dash ? c != '-' : !hex)
                {
                    return false;
                }
            }

            for (int i = UuidLength + 1; i < value.Length; i++)
            {
                char c = value[i];
                if (!IsAlphanumeric(c) && c != '.' && c != '_' && c != '~' && c != '-')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Base64url sans remplissage, 1 à 43 caractères, autre que <c>resync</c>.</summary>
        public static bool IsValidJoinToken(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxTokenLength || value == ResyncSegment)
            {
                return false;
            }

            foreach (char c in value)
            {
                if (!IsAlphanumeric(c) && c != '-' && c != '_')
                {
                    return false;
                }
            }

            return true;
        }

        static bool IsAlphanumeric(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

        static bool IsDigits(string s)
        {
            if (s.Length == 0 || s.Length > 4)
            {
                return false;
            }

            foreach (char c in s)
            {
                if (c < '0' || c > '9')
                {
                    return false;
                }
            }

            return true;
        }
    }
}
