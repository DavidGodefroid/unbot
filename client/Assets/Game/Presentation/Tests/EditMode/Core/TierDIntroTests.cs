using System;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Écran de premier lancement du niveau D (ADR 0016, point 11).</summary>
    public sealed class TierDIntroTests
    {
        private static readonly DeviceTier[] OtherTiers = { DeviceTier.A, DeviceTier.B, DeviceTier.C };

        [Test]
        public void The_intro_text_is_the_exact_text_of_the_adr_in_french()
        {
            Assert.AreEqual(
                "Votre téléphone ne prend pas en charge ARCore. Unbot passe en mode simplifié : restez sur place et tournez-vous pour viser. "
                + "Les obstacles réels ne vous protègent pas et ne cachent pas les robots. L'escouade n'est pas disponible, et vos scores n'entrent pas dans les classements.",
                TierDIntro.Text(new TextTable(Language.French)));
            Assert.Throws<ArgumentNullException>(() => TierDIntro.Text(null));
        }

        [Test]
        public void The_intro_text_has_a_faithful_english_translation()
        {
            Assert.AreEqual(
                "Your phone does not support ARCore. Unbot switches to a simplified mode: stay where you are and turn to aim. "
                + "Real obstacles do not protect you and do not hide the robots. Squads are not available, and your scores do not count in the leaderboards.",
                TierDIntro.Text(new TextTable(Language.English)));
        }

        [Test]
        public void The_intro_shows_once_on_a_tier_d_phone_and_reports_that_it_was_seen()
        {
            var intro = new TierDIntro(DeviceTier.D, alreadySeen: false);
            int seen = 0;
            intro.Seen += () => seen++;
            Assert.IsTrue(intro.Visible);

            intro.Dismiss();
            Assert.IsFalse(intro.Visible);
            Assert.AreEqual(1, seen, "l'appli mémorise l'écran vu");
            intro.Dismiss();
            Assert.AreEqual(1, seen, "un second appui ne fait rien");

            var next = new TierDIntro(DeviceTier.D, alreadySeen: true);
            Assert.IsFalse(next.Visible, "lancement suivant : plus d'écran");
        }

        [Test]
        public void The_intro_never_shows_on_tiers_a_b_c()
        {
            foreach (DeviceTier tier in OtherTiers)
            {
                var intro = new TierDIntro(tier, alreadySeen: false);
                int seen = 0;
                intro.Seen += () => seen++;
                Assert.IsFalse(intro.Visible, tier.ToString());
                intro.Dismiss();
                Assert.AreEqual(0, seen, tier.ToString());
            }
        }
    }
}
