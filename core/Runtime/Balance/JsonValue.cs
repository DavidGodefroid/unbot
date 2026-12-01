using System;
using System.Collections.Generic;

namespace Game.Core.Balance
{
    internal enum JsonKind
    {
        Null,
        Boolean,
        Number,
        String,
        Array,
        Object,
    }

    /// <summary>Valeur JSON immuable produite par <see cref="JsonReader"/>.</summary>
    internal sealed class JsonValue
    {
        public static readonly JsonValue Null = new JsonValue(JsonKind.Null, false, 0, null, null, null);

        private readonly bool boolean;
        private readonly double number;
        private readonly string? text;
        private readonly IReadOnlyList<JsonValue>? items;
        private readonly IReadOnlyDictionary<string, JsonValue>? members;

        private JsonValue(
            JsonKind kind,
            bool boolean,
            double number,
            string? text,
            IReadOnlyList<JsonValue>? items,
            IReadOnlyDictionary<string, JsonValue>? members)
        {
            Kind = kind;
            this.boolean = boolean;
            this.number = number;
            this.text = text;
            this.items = items;
            this.members = members;
        }

        public JsonKind Kind { get; }

        public bool Boolean => Kind == JsonKind.Boolean ? boolean : throw Wrong(JsonKind.Boolean);

        public double Number => Kind == JsonKind.Number ? number : throw Wrong(JsonKind.Number);

        public string Text => text ?? throw Wrong(JsonKind.String);

        public IReadOnlyList<JsonValue> Items => items ?? throw Wrong(JsonKind.Array);

        public IReadOnlyDictionary<string, JsonValue> Members => members ?? throw Wrong(JsonKind.Object);

        public static JsonValue FromBoolean(bool value)
        {
            return new JsonValue(JsonKind.Boolean, value, 0, null, null, null);
        }

        public static JsonValue FromNumber(double value)
        {
            return new JsonValue(JsonKind.Number, false, value, null, null, null);
        }

        public static JsonValue FromText(string value)
        {
            return new JsonValue(JsonKind.String, false, 0, value, null, null);
        }

        public static JsonValue FromItems(IReadOnlyList<JsonValue> value)
        {
            return new JsonValue(JsonKind.Array, false, 0, null, value, null);
        }

        public static JsonValue FromMembers(IReadOnlyDictionary<string, JsonValue> value)
        {
            return new JsonValue(JsonKind.Object, false, 0, null, null, value);
        }

        private InvalidOperationException Wrong(JsonKind expected)
        {
            return new InvalidOperationException($"Valeur JSON de type {Kind}, {expected} attendu.");
        }
    }
}
