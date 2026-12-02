using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class TextTableTests
    {
        private static readonly Language[] Languages = { Language.French, Language.English };

        /// <summary>Noms des constantes de <see cref="TextKey"/> et leur valeur.</summary>
        private static Dictionary<string, string> Declared()
        {
            return typeof(TextKey).GetFields(BindingFlags.Public | BindingFlags.Static)
                .ToDictionary(field => field.Name, field => (string)field.GetRawConstantValue());
        }

        /// <summary>Sources de Game.Presentation et Game.App, tests et tables exceptés : vues comprises,
        /// qui ne sont pas compilées ici.</summary>
        private static IEnumerable<string> Sources()
        {
            string game = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "..", ".."));
            string[] tables = { "TextKey.cs", "FrenchTexts.cs", "EnglishTexts.cs" };
            return new[] { "Presentation", "App" }
                .SelectMany(assembly => Directory.EnumerateFiles(Path.Combine(game, assembly), "*.cs", SearchOption.AllDirectories))
                .Where(path => !path.Replace('\\', '/').Contains("/Tests/") && !tables.Contains(Path.GetFileName(path)));
        }

        [Test]
        public void Every_declared_key_has_a_text_in_each_language_and_no_table_has_an_extra_key()
        {
            string[] declared = Declared().Values.ToArray();
            Assert.Greater(declared.Length, 30);
            CollectionAssert.AllItemsAreUnique(declared);
            foreach (Language language in Languages)
            {
                CollectionAssert.AreEquivalent(declared, TextTable.KeysOf(language).ToArray(), language.ToString());
                var texts = new TextTable(language);
                foreach (string key in declared)
                {
                    Assert.IsFalse(string.IsNullOrWhiteSpace(texts.Get(key)), key);
                }
            }
        }

        [Test]
        public void Every_key_used_by_the_code_is_declared_and_every_declared_key_is_used()
        {
            Dictionary<string, string> declared = Declared();
            var used = new HashSet<string>();
            int files = 0;
            foreach (string path in Sources())
            {
                files++;
                foreach (Match match in Regex.Matches(File.ReadAllText(path), @"\bTextKey\.([A-Za-z0-9_]+)"))
                {
                    used.Add(match.Groups[1].Value);
                    Assert.IsTrue(declared.ContainsKey(match.Groups[1].Value), $"{Path.GetFileName(path)} : TextKey.{match.Groups[1].Value} non déclarée");
                }
            }

            Assert.Greater(files, 10, "sources introuvables");
            CollectionAssert.IsEmpty(declared.Keys.Except(used).ToArray(), "clés orphelines");
        }

        [Test]
        public void No_view_writes_a_text_of_its_own()
        {
            var literal = new Regex(@"(\btext\s*=|new\s+Label\(|\.Get\(|\.Format\()\s*""[^""]*\p{L}");
            foreach (string path in Sources())
            {
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    Assert.IsFalse(literal.IsMatch(lines[i]), $"{Path.GetFileName(path)}:{i + 1} : texte en dur");
                }
            }
        }

        [Test]
        public void A_view_helper_refuses_an_unknown_key()
        {
            var texts = new TextTable(Language.French);
            Assert.AreEqual("À couvert", texts.Require(TextKey.HudInCover));
            Assert.Throws<KeyNotFoundException>(() => texts.Require("clé.inexistante"));
            Assert.Throws<KeyNotFoundException>(() => texts.Require(null));
        }

        [Test]
        public void An_unknown_key_is_shown_as_is()
        {
            var texts = new TextTable(Language.English);
            Assert.AreEqual("no.such.key", texts.Get("no.such.key"));
            Assert.AreEqual(string.Empty, texts.Get(null));
        }

        [Test]
        public void Texts_follow_the_language_and_numbers_its_decimal_mark()
        {
            var french = new TextTable(Language.French);
            var english = new TextTable(Language.English);
            Assert.AreEqual("À couvert", french.Get(TextKey.HudInCover));
            Assert.AreEqual("In cover", english.Get(TextKey.HudInCover));
            Assert.AreEqual("2,5", french.OneDecimal(2.5f));
            Assert.AreEqual("2.5", english.OneDecimal(2.5f));
            Assert.AreEqual("1250", TextTable.Number(1250));
            Assert.AreEqual("Reprise dans 42 s", french.Format(TextKey.RecoveryCountdown, TextTable.Number(42)));
        }

        [TestCase("French", Language.French)]
        [TestCase("fr", Language.French)]
        [TestCase("fr-CA", Language.French)]
        [TestCase("FR_fr", Language.French)]
        [TestCase("English", Language.English)]
        [TestCase("German", Language.English)]
        [TestCase("Frisian", Language.English)]
        [TestCase("", Language.English)]
        [TestCase(null, Language.English)]
        public void The_system_language_is_used_when_french_and_english_is_the_fallback(string system, Language expected)
        {
            Assert.AreEqual(expected, TextTable.Resolve(LanguagePreference.System, system));
        }

        [Test]
        public void A_language_chosen_in_the_settings_wins_over_the_system()
        {
            Assert.AreEqual(Language.English, TextTable.Resolve(LanguagePreference.English, "French"));
            Assert.AreEqual(Language.French, TextTable.Resolve(LanguagePreference.French, "German"));
        }

        private static string ThisFile([CallerFilePath] string path = "") => path;
    }
}
