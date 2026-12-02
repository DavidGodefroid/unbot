using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class ScreenNavigatorTests
    {
        private static readonly ScreenId[] TopLevel = { ScreenId.Profile, ScreenId.Leaderboards, ScreenId.Zone, ScreenId.Squad, ScreenId.Settings };
        private static readonly ScreenId[] UnderSettings = { ScreenId.Account, ScreenId.Privacy, ScreenId.Credits };

        private static IEnumerable<ScreenId> All => Enum.GetValues(typeof(ScreenId)).Cast<ScreenId>().Where(s => s != ScreenId.None);

        [Test]
        public void Each_top_level_screen_opens_from_the_pause_screen_and_back_returns_to_it()
        {
            foreach (ScreenId screen in TopLevel)
            {
                var nav = new ScreenNavigator();
                var seen = new List<ScreenId>();
                nav.Changed += seen.Add;
                Assert.IsTrue(nav.Open(screen), screen.ToString());
                Assert.AreEqual(screen, nav.Current);
                nav.Back();
                Assert.AreEqual(ScreenId.None, nav.Current);
                CollectionAssert.AreEqual(new[] { screen, ScreenId.None }, seen);
            }
        }

        [Test]
        public void Account_privacy_and_licences_open_from_the_settings_and_deletion_only_from_the_account()
        {
            foreach (ScreenId screen in UnderSettings)
            {
                var nav = new ScreenNavigator();
                Assert.IsFalse(nav.Open(screen), "pas depuis la pause");
                Assert.IsTrue(nav.Open(ScreenId.Settings));
                Assert.IsTrue(nav.Open(screen));
                nav.Back();
                Assert.AreEqual(ScreenId.Settings, nav.Current);
            }

            var account = new ScreenNavigator();
            account.Open(ScreenId.Settings);
            Assert.IsFalse(account.Open(ScreenId.DeleteAccount), "la suppression passe par l'écran Compte");
            account.Open(ScreenId.Account);
            Assert.IsTrue(account.Open(ScreenId.DeleteAccount));
            account.Back();
            Assert.AreEqual(ScreenId.Account, account.Current);
        }

        [Test]
        public void No_screen_opens_from_an_unrelated_screen_and_none_is_never_opened()
        {
            foreach (ScreenId from in All)
            {
                foreach (ScreenId to in All.Where(to => ScreenNavigator.ParentOf(to) != from))
                {
                    var nav = new ScreenNavigator();
                    Reach(nav, from);
                    Assert.IsFalse(nav.Open(to), $"{from} → {to}");
                    Assert.AreEqual(from, nav.Current);
                }
            }

            Assert.IsFalse(new ScreenNavigator().Open(ScreenId.None));
        }

        [Test]
        public void Close_all_leaves_every_menu_and_each_screen_has_a_title()
        {
            var nav = new ScreenNavigator();
            Reach(nav, ScreenId.DeleteAccount);
            int changes = 0;
            nav.Changed += _ => changes++;
            nav.CloseAll();
            Assert.AreEqual(ScreenId.None, nav.Current);
            nav.CloseAll();
            nav.Back();
            Assert.AreEqual(1, changes, "déjà fermé : aucun changement");
            Assert.AreEqual(TextKey.PauseTitle, ScreenNavigator.TitleKeyOf(ScreenId.None));
            Assert.AreEqual(All.Count(), All.Select(ScreenNavigator.TitleKeyOf).Distinct().Count(s => s != TextKey.PauseTitle));
        }

        /// <summary>Ouvre <paramref name="screen"/> en passant par ses parents.</summary>
        private static void Reach(ScreenNavigator nav, ScreenId screen)
        {
            ScreenId parent = ScreenNavigator.ParentOf(screen);
            if (parent != ScreenId.None)
            {
                Reach(nav, parent);
            }

            Assert.IsTrue(nav.Open(screen));
        }
    }
}
