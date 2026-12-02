using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Net.Json
{
    public enum JsonKind
    {
        Null = 0,
        Bool = 1,
        Number = 2,
        Text = 3,
        Array = 4,
        Map = 5,
    }

    /// <summary>JSON mal formé, champ requis absent ou valeur du mauvais type.</summary>
    public sealed class JsonFormatException : FormatException
    {
        public JsonFormatException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Valeur JSON lue par <see cref="JsonParser"/>. Un nombre garde son texte d'origine : un entier
    /// de 64 bits (la graine d'une rencontre, docs/rpc.md) est lu tel quel, sans passer par un
    /// <c>double</c>. Les noms de champs sont sensibles à la casse. Les accesseurs lèvent
    /// <see cref="JsonFormatException"/> quand le type ne convient pas.
    /// </summary>
    public sealed class JsonValue
    {
        private static readonly JsonValue[] NoItems = Array.Empty<JsonValue>();
        private static readonly char[] NonIntegerMarks = { '.', 'e', 'E' };

        private readonly string _text;
        private readonly bool _flag;
        private readonly List<JsonValue> _items;
        private readonly Dictionary<string, JsonValue> _members;

        internal JsonValue(JsonKind kind, string text = null, bool flag = false, List<JsonValue> items = null, Dictionary<string, JsonValue> members = null)
        {
            Kind = kind;
            _text = text;
            _flag = flag;
            _items = items;
            _members = members;
        }

        public JsonKind Kind { get; }

        /// <summary>Lit un document JSON complet (RFC 8259), sans tolérance.</summary>
        public static JsonValue Parse(string text)
        {
            return new JsonParser(text).ParseDocument();
        }

        /// <summary>Champ d'un objet. Rend faux s'il est absent ou vaut <c>null</c>.</summary>
        public bool TryGet(string name, out JsonValue value)
        {
            Expect(JsonKind.Map);
            return _members.TryGetValue(name, out value) && value.Kind != JsonKind.Null;
        }

        /// <summary>Champ requis d'un objet.</summary>
        public JsonValue Get(string name)
        {
            if (!TryGet(name, out JsonValue value))
            {
                throw new JsonFormatException("champ requis absent : " + name);
            }

            return value;
        }

        public string AsString()
        {
            Expect(JsonKind.Text);
            return _text;
        }

        public bool AsBool()
        {
            Expect(JsonKind.Bool);
            return _flag;
        }

        public IReadOnlyList<JsonValue> AsArray()
        {
            Expect(JsonKind.Array);
            return _items ?? (IReadOnlyList<JsonValue>)NoItems;
        }

        /// <summary>Entier signé de 64 bits exact. Une partie décimale ou un exposant sont refusés.</summary>
        public long AsLong()
        {
            Expect(JsonKind.Number);
            if (_text.IndexOfAny(NonIntegerMarks) >= 0 ||
                !long.TryParse(_text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            {
                throw new JsonFormatException("entier de 64 bits attendu, reçu " + _text);
            }

            return value;
        }

        public int AsInt()
        {
            long value = AsLong();
            if (value < int.MinValue || value > int.MaxValue)
            {
                throw new JsonFormatException("entier de 32 bits attendu, reçu " + _text);
            }

            return (int)value;
        }

        public double AsDouble()
        {
            Expect(JsonKind.Number);
            double value = double.Parse(_text, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (double.IsInfinity(value))
            {
                throw new JsonFormatException("nombre hors bornes : " + _text);
            }

            return value;
        }

        private void Expect(JsonKind kind)
        {
            if (Kind != kind)
            {
                throw new JsonFormatException("type JSON attendu : " + kind + ", reçu : " + Kind);
            }
        }
    }
}
