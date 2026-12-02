using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Avertissement de sécurité : contenu de la section 7, brouillon, versionnage.</summary>
    public sealed class SafetyWarningTests
    {
        /// <summary>Empreinte des textes de la version <see cref="SafetyWarning.Version"/>. Si ce test
        /// échoue, un texte de l'avertissement a changé : incrémenter <see cref="SafetyWarning.Version"/>
        /// (l'écran sera remontré à tous les joueurs) puis recopier ici la nouvelle empreinte.</summary>
        private const string Version1Hash = "93ac88a8b99cc3e6";

        [TestCase(Language.French, "marchez", "conduisant", "inconnus", "propriété privée")]
        [TestCase(Language.English, "walk", "driving", "strangers", "private property")]
        public void The_screen_lists_the_four_rules_of_section_7_in_order_and_says_it_is_a_draft(Language language, string step, string driving, string people, string property)
        {
            var texts = new TextTable(language);
            string screen = SafetyWarning.Text(texts);
            int a = screen.IndexOf(step, System.StringComparison.Ordinal);
            int b = screen.IndexOf(driving, System.StringComparison.Ordinal);
            int c = screen.IndexOf(people, System.StringComparison.Ordinal);
            int d = screen.IndexOf(property, System.StringComparison.Ordinal);
            Assert.That(new[] { a, b, c, d }, Is.All.GreaterThan(0), screen);
            Assert.That(new[] { a, b, c, d }, Is.Ordered, "ordre de la section 7");
            Assert.IsTrue(screen.StartsWith(texts.Get(TextKey.WarningTitle), System.StringComparison.Ordinal));
            Assert.IsTrue(SafetyWarning.IsDraft, "textes à valider par l'humain");
            Assert.IsTrue(screen.EndsWith(texts.Get(TextKey.LegalDraft), System.StringComparison.Ordinal), "mention de brouillon à l'écran");
            Assert.AreEqual(4, SafetyWarning.RuleKeys.Length);
        }

        [Test]
        public void Changing_a_warning_text_requires_a_new_content_version()
        {
            Assert.AreEqual("1", SafetyWarning.Version);
            Assert.AreEqual(Version1Hash, SafetyWarning.ContentHash(),
                "texte de l'avertissement modifié : incrémenter SafetyWarning.Version et mettre à jour l'empreinte");
        }
    }
}
