using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class TextTableTests
    {
        [Test]
        public void Every_key_has_a_french_and_an_english_text()
        {
            string[] declared = typeof(TextKey).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(field => (string)field.GetRawConstantValue())
                .ToArray();
            Assert.Greater(declared.Length, 30);
            CollectionAssert.AreEquivalent(declared, TextTable.Keys.ToArray());
            foreach (Language language in new[] { Language.French, Language.English })
            {
                var texts = new TextTable(language);
                foreach (string key in declared)
                {
                    Assert.IsFalse(string.IsNullOrWhiteSpace(texts.Get(key)), key);
                    Assert.AreNotEqual(key, texts.Get(key), key);
                }
            }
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
    }
}
