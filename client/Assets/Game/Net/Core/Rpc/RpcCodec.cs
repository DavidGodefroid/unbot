using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Core.Contracts;
using Game.Net.Json;

namespace Game.Net
{
    /// <summary>
    /// Conversion JSON des sept RPC de docs/rpc.md, dans les deux sens : le client écrit les
    /// entrées et lit les sorties ; l'autre sens sert aux tests (serveur simulé, aller-retour).
    /// Champs en <c>snake_case</c>, énumérations en chaînes, dates RFC 3339 en UTC. À la lecture, un
    /// champ inconnu est ignoré ; un champ requis absent, du mauvais type ou une valeur
    /// d'énumération inconnue lèvent <see cref="JsonFormatException"/>.
    /// </summary>
    public static partial class RpcCodec
    {
        private static readonly string[] Weapons = { "PISTOL", "ASSAULT_RIFLE", "SNIPER_RIFLE" };
        private static readonly string[] Robots = { "SCOUT", "SOLDIER", "BRUTE", "MARKSMAN" };
        private static readonly string[] Pickups = { "MEDKIT", "AMMO_CRATE", "WEAPON_CRATE" };
        private static readonly string[] Tiers = { "A", "B", "C", "D" };
        private static readonly string[] Boards = { "WEEKLY", "BEST_STREAK" };

        /// <summary>Plus grand décalage horaire lu : 14 heures, la borne de <see cref="DateTimeOffset"/>
        /// (aucun fuseau réel ne va au-delà).</summary>
        private const int MaxOffsetMinutes = 14 * 60;

        public static string Name(WeaponId value) => NameOf(Weapons, (int)value, nameof(WeaponId));

        public static string Name(RobotType value) => NameOf(Robots, (int)value, nameof(RobotType));

        public static string Name(PickupType value) => NameOf(Pickups, (int)value, nameof(PickupType));

        public static string Name(DeviceTier value) => NameOf(Tiers, (int)value, nameof(DeviceTier));

        public static string Name(LeaderboardKind value) => NameOf(Boards, (int)value, nameof(LeaderboardKind));

        /// <summary>Date RFC 3339 en UTC, à la seconde, avec la fraction si elle n'est pas nulle.</summary>
        public static string FormatDate(DateTimeOffset value)
        {
            return value.UtcDateTime.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Lit une date RFC 3339 : <c>2026-12-01T12:30:00Z</c>, fraction de seconde de longueur
        /// quelconque (Go en écrit jusqu'à neuf chiffres, tronqués ici à sept), décalage
        /// <c>Z</c> ou <c>±hh:mm</c> de 14 heures au plus. Le résultat est en UTC. Tout le reste, dont
        /// un décalage plus grand ou un instant hors des années 1 à 9999 une fois ramené en UTC,
        /// lève <see cref="JsonFormatException"/> et rien d'autre.
        /// </summary>
        public static DateTimeOffset ParseDate(string text)
        {
            if (text != null && text.Length >= 20 && (text[10] == 'T' || text[10] == 't') &&
                DateTime.TryParseExact(text.Substring(0, 10) + "T" + text.Substring(11, 8), "yyyy'-'MM'-'dd'T'HH':'mm':'ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local))
            {
                int end = 19;
                long ticks = 0;
                if (text[19] == '.')
                {
                    long scale = TimeSpan.TicksPerSecond / 10;
                    for (end = 20; end < text.Length && text[end] >= '0' && text[end] <= '9'; end++)
                    {
                        ticks += (text[end] - '0') * scale;
                        scale /= 10;
                    }
                }

                if (end != 20 && TryParseOffset(text.Substring(end), out TimeSpan offset))
                {
                    // Calcul en ticks UTC : hors de ses bornes, DateTimeOffset lèverait ArgumentOutOfRangeException.
                    long utc = local.Ticks + ticks - offset.Ticks;
                    if (utc >= DateTime.MinValue.Ticks && utc <= DateTime.MaxValue.Ticks)
                    {
                        return new DateTimeOffset(utc, TimeSpan.Zero);
                    }
                }
            }

            throw new JsonFormatException("date RFC 3339 attendue, reçu : " + text);
        }

        private static bool TryParseOffset(string zone, out TimeSpan offset)
        {
            offset = TimeSpan.Zero;
            if (zone == "Z" || zone == "z")
            {
                return true;
            }

            if (zone.Length != 6 || (zone[0] != '+' && zone[0] != '-') || zone[3] != ':' ||
                !int.TryParse(zone.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours) ||
                !int.TryParse(zone.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) ||
                minutes > 59 || (hours * 60) + minutes > MaxOffsetMinutes)
            {
                return false;
            }

            offset = new TimeSpan(hours, minutes, 0);
            offset = zone[0] == '-' ? offset.Negate() : offset;
            return true;
        }

        private static string NameOf(string[] names, int index, string type)
        {
            return index >= 0 && index < names.Length ? names[index] : throw new ArgumentOutOfRangeException(type, index, "valeur d'énumération inconnue");
        }

        private static int IndexOf(string[] names, JsonValue value, string type)
        {
            int index = Array.IndexOf(names, value.AsString());
            return index >= 0 ? index : throw new JsonFormatException("valeur inconnue pour " + type + " : " + value.AsString());
        }

        private static WeaponId Weapon(JsonValue value) => (WeaponId)IndexOf(Weapons, value, nameof(WeaponId));

        private static uint UInt(JsonValue value)
        {
            long number = value.AsLong();
            return number >= 0 && number <= uint.MaxValue ? (uint)number : throw new JsonFormatException("entier non signé de 32 bits attendu, reçu " + number);
        }

        private static string OptionalString(JsonValue doc, string name)
        {
            return doc.TryGet(name, out JsonValue value) ? value.AsString() : string.Empty;
        }

        private static List<T> ReadList<T>(JsonValue array, Func<JsonValue, T> read)
        {
            var list = new List<T>();
            foreach (JsonValue item in array.AsArray())
            {
                list.Add(read(item));
            }

            return list;
        }

        /// <summary>Ouvre l'objet d'une entrée (version du client) ou d'une sortie (version du serveur).</summary>
        private static JsonWriter Begin()
        {
            return new JsonWriter().BeginObject().Name("api_version").Value(ApiVersion.Current);
        }

        private static string End(JsonWriter writer)
        {
            return writer.EndObject().ToString();
        }

        private static JsonWriter Field(this JsonWriter writer, string name, string value) => writer.Name(name).Value(value);

        private static JsonWriter Field(this JsonWriter writer, string name, long value) => writer.Name(name).Value(value);

        private static JsonWriter Field(this JsonWriter writer, string name, bool value) => writer.Name(name).Value(value);

        private static JsonWriter Field(this JsonWriter writer, string name, float value) => writer.Name(name).Value(value);

        private static JsonWriter Field(this JsonWriter writer, string name, DateTimeOffset value) => writer.Name(name).Value(FormatDate(value));

        private static JsonWriter Items<T>(this JsonWriter writer, string name, IReadOnlyList<T> items, Action<JsonWriter, T> write)
        {
            writer.Name(name).BeginArray();
            foreach (T item in items ?? Array.Empty<T>())
            {
                write(writer, item);
            }

            return writer.EndArray();
        }
    }
}
