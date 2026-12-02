using Game.Core.Contracts;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Message du niveau C au premier lancement (spec, section 4).</summary>
    public sealed class TierNoticeTests
    {
        [Test]
        public void Tier_c_shows_the_notice_during_the_first_scan_only()
        {
            var store = new AppFlowTests.MemoryStore();
            var first = new TierNotice(store, DeviceTier.C);
            first.Update(HudScreen.Scan);
            Assert.IsTrue(first.Visible);
            first.Update(HudScreen.Pause);
            Assert.IsFalse(first.Visible, "masqué en pause, encore à lire");
            Assert.IsFalse(store.Values.ContainsKey(TierNotice.SeenKey));
            first.Update(HudScreen.Scan);
            Assert.IsTrue(first.Visible);

            first.Update(HudScreen.Combat);
            Assert.IsFalse(first.Visible);
            Assert.IsTrue(store.Values.ContainsKey(TierNotice.SeenKey));
            first.Update(HudScreen.Scan);
            Assert.IsFalse(first.Visible, "second scan de la session : plus de message");

            var next = new TierNotice(store, DeviceTier.C);
            next.Update(HudScreen.Scan);
            Assert.IsFalse(next.Visible, "lancement suivant : plus de message");
        }

        [TestCase(DeviceTier.A)]
        [TestCase(DeviceTier.B)]
        public void Tiers_with_depth_show_nothing(DeviceTier tier)
        {
            var store = new AppFlowTests.MemoryStore();
            var notice = new TierNotice(store, tier);
            notice.Update(HudScreen.Scan);
            Assert.IsFalse(notice.Visible);
            notice.Update(HudScreen.Combat);
            Assert.IsEmpty(store.Values, "rien n'est retenu : un passage au niveau C plus tard l'affichera");
        }

        [Test]
        public void The_notice_text_exists_in_both_languages()
        {
            Assert.That(new TextTable(Language.French).Require(TextKey.TierLimited), Does.Contain("profondeur"));
            Assert.That(new TextTable(Language.English).Require(TextKey.TierLimited), Does.Contain("depth"));
        }

        [Test]
        public void The_notice_says_walls_and_large_furniture_hide_the_robots()
        {
            // Annexe E : au niveau C, le rendu masque les robots derrière les volumes faits des plans.
            string french = new TextTable(Language.French).Require(TextKey.TierLimited);
            string english = new TextTable(Language.English).Require(TextKey.TierLimited);
            Assert.That(french, Does.Contain("cachent les robots"));
            Assert.That(french, Does.Not.Contain("ne sont pas cachés"));
            Assert.That(english, Does.Contain("hide the robots"));
            Assert.That(english, Does.Not.Contain("do not hide"));
        }
    }
}
