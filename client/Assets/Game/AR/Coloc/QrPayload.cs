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

    /// <summary>
    /// Contenu du QR code de l'escouade (section 5, étape 2) : identifiant de match et jeton
    /// d'entrée, sous la forme d'un lien <c>unbot://squad/1/&lt;match&gt;/&lt;jeton&gt;</c>.
    /// <list type="bullet">
    /// <item>Versionné : le segment après <c>squad/</c> est la version du format (1).</item>
    /// <item>Borné : 64 caractères pour l'identifiant, 128 pour le jeton, 213 octets pour le
    /// tout, sous la capacité d'un QR code de version 10, niveau M, en mode octet.</item>
    /// <item>Les deux valeurs sont en ASCII imprimable ; tout caractère hors de
    /// <c>A-Z a-z 0-9 - . _ ~</c> est encodé en <c>%XX</c>.</item>
    /// <item>Un lien, pour que l'appareil photo du système puisse ouvrir l'appli : voie
    /// proposée pour que le nouveau joueur obtienne le jeton (README, section Colocalisation,
    /// décision à acter par ADR).</item>
    /// </list>
    /// </summary>
    public readonly struct QrPayload
    {
        public const string Prefix = "unbot://squad/";
        public const int Version = 1;
        public const int MaxMatchIdLength = 64;
        public const int MaxTokenLength = 128;
        public const int MaxEncodedLength = 213;

        public QrPayload(string matchId, string joinToken)
        {
            MatchId = matchId;
            JoinToken = joinToken;
        }

        public string MatchId { get; }

        public string JoinToken { get; }

        /// <summary>Texte du QR code.</summary>
        /// <exception cref="ArgumentException">Valeur vide, trop longue ou hors de l'ASCII imprimable.</exception>
        public string Encode()
        {
            if (!IsValidValue(MatchId, MaxMatchIdLength) || !IsValidValue(JoinToken, MaxTokenLength))
            {
                throw new ArgumentException("Identifiant de match ou jeton vide, trop long ou hors de l'ASCII imprimable.");
            }

            string text = Prefix + Version + "/" + Escape(MatchId) + "/" + Escape(JoinToken);
            if (text.Length > MaxEncodedLength)
            {
                throw new ArgumentException("Contenu du QR code trop long : " + text.Length + " caractères.");
            }

            return text;
        }

        /// <summary>Lit un contenu de QR code. Ne lève jamais d'exception.</summary>
        public static QrPayloadStatus TryDecode(string text, out QrPayload payload)
        {
            payload = default;
            if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return QrPayloadStatus.Foreign;
            }

            if (text.Length > MaxEncodedLength)
            {
                return QrPayloadStatus.Malformed;
            }

            string[] parts = text.Substring(Prefix.Length).Split('/');
            if (parts[0] != Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                return IsDigits(parts[0]) ? QrPayloadStatus.UnsupportedVersion : QrPayloadStatus.Malformed;
            }

            if (parts.Length != 3 || !TryUnescape(parts[1], out string matchId) || !TryUnescape(parts[2], out string token)
                || !IsValidValue(matchId, MaxMatchIdLength) || !IsValidValue(token, MaxTokenLength))
            {
                return QrPayloadStatus.Malformed;
            }

            payload = new QrPayload(matchId, token);
            return QrPayloadStatus.Valid;
        }

        static bool IsValidValue(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length > maxLength)
            {
                return false;
            }

            foreach (char c in value)
            {
                if (c < 0x21 || c > 0x7E)
                {
                    return false;
                }
            }

            return true;
        }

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

        static bool IsUnreserved(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_' || c == '~';
        }

        static string Escape(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (IsUnreserved(c))
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('%').Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
                }
            }

            return sb.ToString();
        }

        static bool TryUnescape(string value, out string result)
        {
            result = null;
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '%')
                {
                    if (i + 2 >= value.Length || !TryHex(value[i + 1], out int hi) || !TryHex(value[i + 2], out int lo))
                    {
                        return false;
                    }

                    char decoded = (char)((hi << 4) | lo);
                    if (IsUnreserved(decoded))
                    {
                        return false; // Forme non canonique : un seul encodage par contenu.
                    }

                    sb.Append(decoded);
                    i += 2;
                }
                else if (IsUnreserved(c))
                {
                    sb.Append(c);
                }
                else
                {
                    return false;
                }
            }

            result = sb.ToString();
            return true;
        }

        static bool TryHex(char c, out int value)
        {
            value = c >= '0' && c <= '9' ? c - '0' : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
            return value >= 0;
        }
    }
}
