using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Presentation
{
    /// <summary>Langues de la v1 (annexe C : « textes en français et en anglais »).</summary>
    public enum Language
    {
        French = 0,
        English = 1,
    }

    /// <summary>Choix de langue des réglages : celle du système, ou une langue imposée.</summary>
    public enum LanguagePreference
    {
        System = 0,
        French = 1,
        English = 2,
    }

    /// <summary>
    /// Table de traduction : une clé de <see cref="TextKey"/>, un texte par langue, tirés de
    /// <see cref="FrenchTexts"/> et <see cref="EnglishTexts"/>. Une clé inconnue est rendue telle
    /// quelle, pour se voir à l'écran ; les tests refusent qu'une clé manque dans une langue, qu'une
    /// clé utilisée par le code ne soit pas déclarée, ou qu'une clé déclarée ne serve nulle part.
    /// </summary>
    public sealed class TextTable
    {
        public TextTable(Language language)
        {
            Language = language;
        }

        public Language Language { get; }

        /// <summary>Clés traduites dans <paramref name="language"/>, pour les tests.</summary>
        public static IEnumerable<string> KeysOf(Language language) => Entries(language).Keys;

        /// <summary>
        /// Langue à afficher : celle imposée par les réglages, sinon le français si la LANGUE du
        /// système est le français, quel que soit le pays (fr-FR, fr-CA, fr-BE, fr-CH…), sinon
        /// l'anglais. Comportement voulu : l'annexe F (« anglais par défaut hors France ») se lit
        /// « hors francophones » ; le pays n'est pas lu, ni la localisation.
        /// </summary>
        /// <param name="preference">Choix des réglages.</param>
        /// <param name="systemLanguage">Langue du système : nom de l'énumération <c>SystemLanguage</c> de Unity
        /// (« French ») ou code de culture (« fr », « fr-CA ») ; vide ou inconnue : anglais.</param>
        public static Language Resolve(LanguagePreference preference, string systemLanguage)
        {
            if (preference != LanguagePreference.System)
            {
                return preference == LanguagePreference.French ? Language.French : Language.English;
            }

            string name = systemLanguage?.Trim() ?? string.Empty;
            bool french = string.Equals(name, "French", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "fr", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("fr-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("fr_", StringComparison.OrdinalIgnoreCase);
            return french ? Language.French : Language.English;
        }

        public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Texte de la clé dans la langue de la table, ou la clé elle-même si elle est inconnue.</summary>
        public string Get(string key)
        {
            return key != null && Entries(Language).TryGetValue(key, out string text) ? text : key ?? string.Empty;
        }

        /// <summary>Texte d'une clé déclarée, pour les aides des vues qui construisent un élément à
        /// partir d'une clé : une clé inconnue y est une erreur de programmation, pas un texte.</summary>
        /// <exception cref="KeyNotFoundException">Clé absente de la table de la langue.</exception>
        public string Require(string key)
        {
            if (key == null || !Entries(Language).TryGetValue(key, out string text))
            {
                throw new KeyNotFoundException(key);
            }

            return text;
        }

        /// <summary>Texte de la clé, avec des arguments déjà mis en forme par <see cref="Number"/>
        /// ou <see cref="OneDecimal"/>.</summary>
        public string Format(string key, params object[] arguments)
        {
            return string.Format(CultureInfo.InvariantCulture, Get(key), arguments);
        }

        /// <summary>Un chiffre après la virgule : virgule en français, point en anglais.</summary>
        public string OneDecimal(float value)
        {
            string text = value.ToString("0.0", CultureInfo.InvariantCulture);
            return Language == Language.French ? text.Replace('.', ',') : text;
        }

        private static IReadOnlyDictionary<string, string> Entries(Language language)
        {
            return language == Language.French ? FrenchTexts.Entries : EnglishTexts.Entries;
        }
    }
}
