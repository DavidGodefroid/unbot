using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Game.Core.Balance
{
    /// <summary>
    /// Lecteur JSON minimal (RFC 8259) : <c>Game.Core</c> n'a aucune dépendance, donc pas de
    /// <c>System.Text.Json</c>. Une erreur lève une <see cref="FormatException"/> qui donne la
    /// ligne et la colonne (à partir de 1). Les clés en double sont refusées.
    /// </summary>
    internal sealed class JsonReader
    {
        private const int MaxDepth = 64;

        private readonly string text;
        private int pos;
        private int depth;

        private JsonReader(string text)
        {
            this.text = text;
        }

        public static JsonValue Parse(string text)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            var reader = new JsonReader(text);
            reader.SkipWhitespace();
            JsonValue value = reader.ReadValue();
            reader.SkipWhitespace();
            if (reader.pos < text.Length)
            {
                throw reader.Error("contenu inattendu après la valeur");
            }

            return value;
        }

        private static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        private JsonValue ReadValue()
        {
            if (pos >= text.Length)
            {
                throw Error("fin de texte inattendue");
            }

            char c = text[pos];
            switch (c)
            {
                case '{':
                    return ReadObject();
                case '[':
                    return ReadArray();
                case '"':
                    return JsonValue.FromText(ReadString());
                case 't':
                    ReadLiteral("true");
                    return JsonValue.FromBoolean(true);
                case 'f':
                    ReadLiteral("false");
                    return JsonValue.FromBoolean(false);
                case 'n':
                    ReadLiteral("null");
                    return JsonValue.Null;
                default:
                    if (c == '-' || IsDigit(c))
                    {
                        return JsonValue.FromNumber(ReadNumber());
                    }

                    throw Error($"caractère inattendu '{c}'");
            }
        }

        private JsonValue ReadObject()
        {
            Enter();
            var members = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            SkipWhitespace();
            if (!TryConsume('}'))
            {
                do
                {
                    SkipWhitespace();
                    if (pos >= text.Length || text[pos] != '"')
                    {
                        throw Error("nom de clé attendu");
                    }

                    int keyStart = pos;
                    string key = ReadString();
                    if (members.ContainsKey(key))
                    {
                        pos = keyStart;
                        throw Error($"clé en double \"{key}\"");
                    }

                    SkipWhitespace();
                    Expect(':');
                    SkipWhitespace();
                    members.Add(key, ReadValue());
                    SkipWhitespace();
                }
                while (TryConsume(','));
                Expect('}');
            }

            depth--;
            return JsonValue.FromMembers(members);
        }

        private JsonValue ReadArray()
        {
            Enter();
            var items = new List<JsonValue>();
            SkipWhitespace();
            if (!TryConsume(']'))
            {
                do
                {
                    SkipWhitespace();
                    items.Add(ReadValue());
                    SkipWhitespace();
                }
                while (TryConsume(','));
                Expect(']');
            }

            depth--;
            return JsonValue.FromItems(items.AsReadOnly());
        }

        private void Enter()
        {
            if (++depth > MaxDepth)
            {
                throw Error($"imbrication de plus de {MaxDepth} niveaux");
            }

            pos++;
        }

        private string ReadString()
        {
            pos++;
            var sb = new StringBuilder();
            while (true)
            {
                if (pos >= text.Length)
                {
                    throw Error("chaîne non terminée");
                }

                char c = text[pos];
                if (c == '"')
                {
                    pos++;
                    return sb.ToString();
                }

                if (c < ' ')
                {
                    throw Error("caractère de contrôle dans une chaîne");
                }

                pos++;
                sb.Append(c == '\\' ? ReadEscape() : c);
            }
        }

        private char ReadEscape()
        {
            if (pos >= text.Length)
            {
                throw Error("chaîne non terminée");
            }

            char c = text[pos++];
            switch (c)
            {
                case '"':
                case '\\':
                case '/':
                    return c;
                case 'b':
                    return '\b';
                case 'f':
                    return '\f';
                case 'n':
                    return '\n';
                case 'r':
                    return '\r';
                case 't':
                    return '\t';
                case 'u':
                    if (pos + 4 <= text.Length && ushort.TryParse(
                        text.AsSpan(pos, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
                    {
                        pos += 4;
                        return (char)code;
                    }

                    pos--;
                    throw Error("séquence \\u invalide");
                default:
                    pos--;
                    throw Error($"échappement inconnu '\\{c}'");
            }
        }

        private double ReadNumber()
        {
            int start = pos;
            TryConsume('-');
            if (TryConsume('0'))
            {
                if (pos < text.Length && IsDigit(text[pos]))
                {
                    throw Error("zéro en tête de nombre");
                }
            }
            else
            {
                ReadDigits();
            }

            if (TryConsume('.'))
            {
                ReadDigits();
            }

            if (TryConsume('e') || TryConsume('E'))
            {
                if (!TryConsume('+'))
                {
                    TryConsume('-');
                }

                ReadDigits();
            }

            return double.Parse(text.AsSpan(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private void ReadDigits()
        {
            int start = pos;
            while (pos < text.Length && IsDigit(text[pos]))
            {
                pos++;
            }

            if (pos == start)
            {
                throw Error("chiffre attendu");
            }
        }

        private void ReadLiteral(string literal)
        {
            if (string.CompareOrdinal(text, pos, literal, 0, literal.Length) != 0)
            {
                throw Error($"valeur inconnue, « {literal} » attendu");
            }

            pos += literal.Length;
        }

        private void SkipWhitespace()
        {
            while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t' || text[pos] == '\n' || text[pos] == '\r'))
            {
                pos++;
            }
        }

        private bool TryConsume(char c)
        {
            if (pos < text.Length && text[pos] == c)
            {
                pos++;
                return true;
            }

            return false;
        }

        private void Expect(char c)
        {
            if (!TryConsume(c))
            {
                throw Error($"'{c}' attendu");
            }
        }

        private FormatException Error(string message)
        {
            int line = 1;
            int column = 1;
            for (int i = 0; i < pos && i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }

            return new FormatException($"JSON invalide (ligne {line}, colonne {column}) : {message}.");
        }
    }
}
