using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Game.Net.Json
{
    /// <summary>
    /// Écrivain JSON minimal : objets, tableaux, chaînes échappées, nombres en culture invariante.
    /// Les virgules sont posées automatiquement. Un nombre non fini est refusé (JSON n'en a pas).
    /// </summary>
    public sealed class JsonWriter
    {
        private readonly StringBuilder _sb = new StringBuilder();
        private readonly List<bool> _hasItems = new List<bool>();
        private bool _afterName;

        public JsonWriter BeginObject()
        {
            return Open('{');
        }

        public JsonWriter EndObject()
        {
            return Close('}');
        }

        public JsonWriter BeginArray()
        {
            return Open('[');
        }

        public JsonWriter EndArray()
        {
            return Close(']');
        }

        public JsonWriter Name(string name)
        {
            Separate();
            AppendString(name);
            _sb.Append(':');
            _afterName = true;
            return this;
        }

        public JsonWriter Value(string value)
        {
            Separate();
            if (value == null)
            {
                _sb.Append("null");
            }
            else
            {
                AppendString(value);
            }

            return this;
        }

        public JsonWriter Value(bool value)
        {
            return Raw(value ? "true" : "false");
        }

        public JsonWriter Value(long value)
        {
            return Raw(value.ToString(CultureInfo.InvariantCulture));
        }

        public JsonWriter Value(ulong value)
        {
            return Raw(value.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>Écriture qui redonne le même <c>float</c> à la lecture (34.5, pas 34.500000001).</summary>
        public JsonWriter Value(float value)
        {
            RequireFinite(value);
            return Raw(value.ToString("R", CultureInfo.InvariantCulture));
        }

        public JsonWriter Value(double value)
        {
            RequireFinite(value);
            return Raw(value.ToString("R", CultureInfo.InvariantCulture));
        }

        public override string ToString()
        {
            return _sb.ToString();
        }

        private static void RequireFinite(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentException("Un nombre JSON doit être fini.", nameof(value));
            }
        }

        private JsonWriter Raw(string text)
        {
            Separate();
            _sb.Append(text);
            return this;
        }

        private JsonWriter Open(char bracket)
        {
            Separate();
            _sb.Append(bracket);
            _hasItems.Add(false);
            return this;
        }

        private JsonWriter Close(char bracket)
        {
            _hasItems.RemoveAt(_hasItems.Count - 1);
            _sb.Append(bracket);
            return this;
        }

        /// <summary>Pose la virgule, sauf pour la première valeur d'un conteneur et pour la valeur d'un nom.</summary>
        private void Separate()
        {
            if (_afterName)
            {
                _afterName = false;
                return;
            }

            int top = _hasItems.Count - 1;
            if (top >= 0)
            {
                if (_hasItems[top])
                {
                    _sb.Append(',');
                }

                _hasItems[top] = true;
            }
        }

        private void AppendString(string value)
        {
            _sb.Append('"');
            foreach (char c in value)
            {
                if (c == '"' || c == '\\')
                {
                    _sb.Append('\\').Append(c);
                }
                else if (c < ' ')
                {
                    _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    _sb.Append(c);
                }
            }

            _sb.Append('"');
        }
    }
}
