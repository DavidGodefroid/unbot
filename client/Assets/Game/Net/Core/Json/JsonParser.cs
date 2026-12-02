using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Net.Json
{
    /// <summary>
    /// Lecteur JSON strict (RFC 8259), écrit à la main : ni <c>JsonUtility</c> ni bibliothèque.
    /// Refuse commentaires, virgules finales, zéros de tête, caractères de contrôle dans une
    /// chaîne et tout texte après le document. Une clé répétée garde sa dernière valeur.
    /// </summary>
    internal sealed class JsonParser
    {
        private const int MaxDepth = 64;

        private readonly string _text;
        private int _pos;

        public JsonParser(string text)
        {
            _text = text ?? throw new JsonFormatException("document JSON absent");
        }

        public JsonValue ParseDocument()
        {
            JsonValue value = ParseValue(0);
            SkipWhitespace();
            if (_pos != _text.Length)
            {
                throw Error("texte inattendu après le document");
            }

            return value;
        }

        private static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        private JsonValue ParseValue(int depth)
        {
            if (depth > MaxDepth)
            {
                throw Error("imbrication trop profonde");
            }

            SkipWhitespace();
            char c = Peek();
            switch (c)
            {
                case '{':
                    return ParseObject(depth);
                case '[':
                    return ParseArray(depth);
                case '"':
                    return new JsonValue(JsonKind.Text, ParseString());
                case 't':
                    Literal("true");
                    return new JsonValue(JsonKind.Bool, flag: true);
                case 'f':
                    Literal("false");
                    return new JsonValue(JsonKind.Bool, flag: false);
                case 'n':
                    Literal("null");
                    return new JsonValue(JsonKind.Null);
                default:
                    if (c == '-' || IsDigit(c))
                    {
                        return new JsonValue(JsonKind.Number, ParseNumber());
                    }

                    throw Error(_pos >= _text.Length ? "fin inattendue" : "caractère inattendu");
            }
        }

        private JsonValue ParseObject(int depth)
        {
            var members = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            _pos++;
            SkipWhitespace();
            if (Peek() == '}')
            {
                _pos++;
                return new JsonValue(JsonKind.Map, members: members);
            }

            while (true)
            {
                SkipWhitespace();
                if (Peek() != '"')
                {
                    throw Error("nom de champ attendu");
                }

                string name = ParseString();
                SkipWhitespace();
                Consume(':');
                members[name] = ParseValue(depth + 1);
                SkipWhitespace();
                if (Peek() == '}')
                {
                    _pos++;
                    return new JsonValue(JsonKind.Map, members: members);
                }

                Consume(',');
            }
        }

        private JsonValue ParseArray(int depth)
        {
            var items = new List<JsonValue>();
            _pos++;
            SkipWhitespace();
            if (Peek() == ']')
            {
                _pos++;
                return new JsonValue(JsonKind.Array, items: items);
            }

            while (true)
            {
                items.Add(ParseValue(depth + 1));
                SkipWhitespace();
                if (Peek() == ']')
                {
                    _pos++;
                    return new JsonValue(JsonKind.Array, items: items);
                }

                Consume(',');
            }
        }

        private string ParseString()
        {
            var sb = new StringBuilder();
            _pos++;
            while (true)
            {
                if (_pos >= _text.Length)
                {
                    throw Error("chaîne non terminée");
                }

                char c = _text[_pos++];
                if (c == '"')
                {
                    return sb.ToString();
                }

                if (c < ' ')
                {
                    throw Error("caractère de contrôle dans une chaîne");
                }

                sb.Append(c == '\\' ? ParseEscape() : c);
            }
        }

        private char ParseEscape()
        {
            char c = Peek();
            _pos++;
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
                    int code = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        char h = Peek();
                        if (!Uri.IsHexDigit(h))
                        {
                            throw Error("chiffre hexadécimal attendu");
                        }

                        code = (code << 4) | Uri.FromHex(h);
                        _pos++;
                    }

                    return (char)code;
                default:
                    throw Error("échappement inconnu");
            }
        }

        /// <summary>Grammaire de la RFC : -? (0 | [1-9][0-9]*) (.[0-9]+)? ([eE][+-]?[0-9]+)?</summary>
        private string ParseNumber()
        {
            int start = _pos;
            if (Peek() == '-')
            {
                _pos++;
            }

            if (Peek() == '0')
            {
                _pos++;
                if (IsDigit(Peek()))
                {
                    throw Error("zéro de tête dans un nombre");
                }
            }
            else
            {
                Digits();
            }

            if (Peek() == '.')
            {
                _pos++;
                Digits();
            }

            if (Peek() == 'e' || Peek() == 'E')
            {
                _pos++;
                if (Peek() == '+' || Peek() == '-')
                {
                    _pos++;
                }

                Digits();
            }

            return _text.Substring(start, _pos - start);
        }

        private void Digits()
        {
            if (!IsDigit(Peek()))
            {
                throw Error("chiffre attendu");
            }

            while (IsDigit(Peek()))
            {
                _pos++;
            }
        }

        private void Literal(string word)
        {
            if (string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0)
            {
                throw Error("valeur inconnue");
            }

            _pos += word.Length;
        }

        private void Consume(char expected)
        {
            if (Peek() != expected)
            {
                throw Error("« " + expected + " » attendu");
            }

            _pos++;
        }

        private char Peek()
        {
            return _pos < _text.Length ? _text[_pos] : '\0';
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && (_text[_pos] == ' ' || _text[_pos] == '\t' || _text[_pos] == '\n' || _text[_pos] == '\r'))
            {
                _pos++;
            }
        }

        private JsonFormatException Error(string message)
        {
            return new JsonFormatException("JSON mal formé à la position " + _pos + " : " + message);
        }
    }
}
