using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Core.Balance
{
    /// <summary>
    /// Objet JSON d'un fichier de réglage, avec des accesseurs typés. Toute clé manquante ou de
    /// mauvais type lève une <see cref="BalanceConfigException"/> qui nomme le fichier et le
    /// chemin de la clé (<c>weapons.PISTOL.damage</c>, <c>area_tiers[1].base_budget</c>).
    /// </summary>
    internal sealed class BalanceNode
    {
        private readonly string file;
        private readonly string path;
        private readonly IReadOnlyDictionary<string, JsonValue> members;

        private BalanceNode(string file, string path, IReadOnlyDictionary<string, JsonValue> members)
        {
            this.file = file;
            this.path = path;
            this.members = members;
        }

        public static BalanceNode Parse(string file, string? json)
        {
            if (json == null)
            {
                throw new BalanceConfigException(file, null, $"{file} : contenu du fichier absent.", null);
            }

            JsonValue root;
            try
            {
                root = JsonReader.Parse(json);
            }
            catch (FormatException e)
            {
                throw new BalanceConfigException(file, null, $"{file} : {e.Message}", e);
            }

            if (root.Kind != JsonKind.Object)
            {
                throw new BalanceConfigException(file, null, $"{file} : objet attendu à la racine, {Describe(root.Kind)} trouvé.", null);
            }

            return new BalanceNode(file, string.Empty, root.Members);
        }

        /// <summary>Nom JSON d'une valeur d'énumération : <c>AssaultRifle</c> devient <c>ASSAULT_RIFLE</c>.</summary>
        public static string JsonName(Enum value)
        {
            string name = value.ToString();
            var sb = new StringBuilder(name.Length + 2);
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]))
                {
                    sb.Append('_');
                }

                sb.Append(char.ToUpperInvariant(name[i]));
            }

            return sb.ToString();
        }

        public bool Has(string key)
        {
            return members.ContainsKey(key);
        }

        public int Int(string key)
        {
            return ToInt(key, Require(key, JsonKind.Number, false)!);
        }

        public int? NullableInt(string key)
        {
            JsonValue? value = Require(key, JsonKind.Number, true);
            return value == null ? (int?)null : ToInt(key, value);
        }

        public float Float(string key)
        {
            return ToFloat(key, Require(key, JsonKind.Number, false)!);
        }

        public float? NullableFloat(string key)
        {
            JsonValue? value = Require(key, JsonKind.Number, true);
            return value == null ? (float?)null : ToFloat(key, value);
        }

        public bool Bool(string key)
        {
            return Require(key, JsonKind.Boolean, false)!.Boolean;
        }

        public string Text(string key)
        {
            return Require(key, JsonKind.String, false)!.Text;
        }

        public T Enum<T>(string key)
            where T : struct, Enum
        {
            return ToEnum<T>(key, Require(key, JsonKind.String, false)!);
        }

        public BalanceNode Object(string key)
        {
            return new BalanceNode(file, PathOf(key), Require(key, JsonKind.Object, false)!.Members);
        }

        public FloatRange Range(string key)
        {
            return new FloatRange(Object(key));
        }

        public FloatRange? NullableRange(string key)
        {
            JsonValue? value = Require(key, JsonKind.Object, true);
            return value == null ? null : new FloatRange(new BalanceNode(file, PathOf(key), value.Members));
        }

        public IReadOnlyList<BalanceNode> Objects(string key)
        {
            IReadOnlyList<JsonValue> items = Require(key, JsonKind.Array, false)!.Items;
            var nodes = new BalanceNode[items.Count];
            for (int i = 0; i < nodes.Length; i++)
            {
                string itemKey = key + "[" + i + "]";
                nodes[i] = new BalanceNode(file, PathOf(itemKey), Check(itemKey, items[i], JsonKind.Object).Members);
            }

            return nodes;
        }

        public IReadOnlyList<T> Enums<T>(string key)
            where T : struct, Enum
        {
            IReadOnlyList<JsonValue> items = Require(key, JsonKind.Array, false)!.Items;
            var values = new T[items.Count];
            for (int i = 0; i < values.Length; i++)
            {
                string itemKey = key + "[" + i + "]";
                values[i] = ToEnum<T>(itemKey, Check(itemKey, items[i], JsonKind.String));
            }

            return Array.AsReadOnly(values);
        }

        private static string Describe(JsonKind kind)
        {
            switch (kind)
            {
                case JsonKind.Null:
                    return "null";
                case JsonKind.Boolean:
                    return "booléen";
                case JsonKind.Number:
                    return "nombre";
                case JsonKind.String:
                    return "chaîne";
                case JsonKind.Array:
                    return "tableau";
                default:
                    return "objet";
            }
        }

        private JsonValue? Require(string key, JsonKind kind, bool nullable)
        {
            if (!members.TryGetValue(key, out JsonValue? value))
            {
                string full = PathOf(key);
                throw new BalanceConfigException(file, full, $"{file} : clé « {full} » manquante.", null);
            }

            return nullable && value.Kind == JsonKind.Null ? null : Check(key, value, kind);
        }

        private JsonValue Check(string key, JsonValue value, JsonKind kind)
        {
            return value.Kind == kind ? value : throw Wrong(key, Describe(kind), Describe(value.Kind));
        }

        private int ToInt(string key, JsonValue value)
        {
            double number = value.Number;
            if (number != Math.Floor(number) || number < int.MinValue || number > int.MaxValue)
            {
                throw Wrong(key, "entier", "nombre " + number.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }

            return (int)number;
        }

        private float ToFloat(string key, JsonValue value)
        {
            float number = (float)value.Number;
            return float.IsInfinity(number) ? throw Wrong(key, "nombre représentable en simple précision", "nombre trop grand") : number;
        }

        private T ToEnum<T>(string key, JsonValue value)
            where T : struct, Enum
        {
            var names = new List<string>();
            foreach (T candidate in System.Enum.GetValues(typeof(T)))
            {
                string name = JsonName(candidate);
                if (name == value.Text)
                {
                    return candidate;
                }

                names.Add(name);
            }

            throw Wrong(key, "une valeur parmi " + string.Join(", ", names), "\"" + value.Text + "\"");
        }

        private BalanceConfigException Wrong(string key, string expected, string actual)
        {
            string full = PathOf(key);
            return new BalanceConfigException(file, full, $"{file} : clé « {full} » : {expected} attendu, {actual} trouvé.", null);
        }

        private string PathOf(string key)
        {
            return path.Length == 0 ? key : path + "." + key;
        }
    }
}
