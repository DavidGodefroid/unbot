using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Présentation du niveau D (ADR 0016, points 6, 7, 9, 10 et 11) ; niveaux A, B, C inchangés.</summary>
    public sealed class TierDTests
    {
        private static readonly DeviceTier[] OtherTiers = { DeviceTier.A, DeviceTier.B, DeviceTier.C };

        private static FakeWorldGeometry OpenRoom()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f);
            room.PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f);
            return room;
        }

        private static SimRig InCombat(DeviceTier tier)
        {
            var rig = new SimRig(OpenRoom());
            rig.Hud.Tier = tier;
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Combat, 5));
            return rig;
        }

        [Test]
        public void The_intro_text_is_the_exact_text_of_the_adr_in_french()
        {
            Assert.AreEqual(
                "Votre téléphone ne prend pas en charge ARCore. Unbot passe en mode simplifié : restez sur place et tournez-vous pour viser. "
                + "Les obstacles réels ne vous protègent pas et ne cachent pas les robots. L'escouade n'est pas disponible, et vos scores n'entrent pas dans les classements.",
                TierDIntro.Text(new TextTable(Language.French)));
        }

        [Test]
        public void The_intro_text_has_a_faithful_english_translation()
        {
            string text = TierDIntro.Text(new TextTable(Language.English));
            Assert.AreEqual(
                "Your phone does not support ARCore. Unbot switches to a simplified mode: stay where you are and turn to aim. "
                + "Real obstacles do not protect you and do not hide the robots. Squads are not available, and your scores do not count in the leaderboards.",
                text);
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

        [Test]
        public void Tier_d_never_shows_the_in_cover_icon_and_other_tiers_still_do()
        {
            // Pendant le scan, aucun robot : la simulation tient le joueur à couvert.
            foreach (DeviceTier tier in OtherTiers)
            {
                var rig = new SimRig(OpenRoom());
                rig.Hud.Tier = tier;
                rig.Step();
                Assert.IsTrue(rig.Sim.InCover);
                Assert.IsTrue(rig.Hud.InCover, tier.ToString());
            }

            var d = new SimRig(OpenRoom());
            d.Hud.Tier = DeviceTier.D;
            d.Step();
            Assert.IsTrue(d.Sim.InCover);
            Assert.IsFalse(d.Hud.InCover);
        }

        [Test]
        public void The_recenter_button_is_shown_in_combat_at_tier_d_only()
        {
            foreach (DeviceTier tier in OtherTiers)
            {
                Assert.IsFalse(InCombat(tier).Hud.ShowRecenter, tier.ToString());
            }

            SimRig rig = InCombat(DeviceTier.D);
            Assert.IsTrue(rig.Hud.ShowRecenter);
            rig.UserPaused = true;
            rig.Step();
            Assert.AreEqual(HudScreen.Pause, rig.Hud.Screen);
            Assert.IsFalse(rig.Hud.ShowRecenter, "pas de bouton par-dessus la pause");
        }

        [Test]
        public void The_pickup_gauge_follows_the_aim_progress_at_tier_d_only()
        {
            SimRig rig = InCombat(DeviceTier.D);
            Assert.IsFalse(rig.Hud.ShowPickupGauge, "aucun objet visé");

            rig.Hud.SetPickupAim(0.4f);
            Assert.AreEqual(0.4f, rig.Hud.PickupAimProgress);
            Assert.IsTrue(rig.Hud.ShowPickupGauge);
            rig.Hud.SetPickupAim(1.7f);
            Assert.AreEqual(1f, rig.Hud.PickupAimProgress);
            rig.Hud.SetPickupAim(-0.2f);
            Assert.AreEqual(0f, rig.Hud.PickupAimProgress);
            Assert.IsFalse(rig.Hud.ShowPickupGauge);
            rig.Hud.SetPickupAim(float.NaN);
            Assert.AreEqual(0f, rig.Hud.PickupAimProgress);

            rig.Hud.SetPickupAim(0.5f);
            rig.UserPaused = true;
            rig.Step();
            Assert.IsFalse(rig.Hud.ShowPickupGauge, "pas de jauge par-dessus la pause");

            foreach (DeviceTier tier in OtherTiers)
            {
                SimRig other = InCombat(tier);
                other.Hud.SetPickupAim(0.5f);
                Assert.IsFalse(other.Hud.ShowPickupGauge, tier.ToString());
            }
        }

        [Test]
        public void Tier_d_replaces_the_squad_button_with_an_explanation()
        {
            foreach (DeviceTier tier in OtherTiers)
            {
                Assert.IsTrue(InCombat(tier).Hud.SquadAvailable, tier.ToString());
            }

            Assert.IsFalse(InCombat(DeviceTier.D).Hud.SquadAvailable);
            Assert.AreEqual("L'escouade n'est pas disponible sur ce téléphone.", new TextTable(Language.French).Get(TextKey.SquadUnavailableTierD));
            Assert.AreEqual("Squads are not available on this phone.", new TextTable(Language.English).Get(TextKey.SquadUnavailableTierD));
        }

        [Test]
        public void The_navigator_refuses_the_squad_screen_when_the_squad_is_unavailable()
        {
            var nav = new ScreenNavigator { SquadUnavailable = true };
            Assert.IsFalse(nav.Open(ScreenId.Squad));
            Assert.AreEqual(ScreenId.None, nav.Current);
            Assert.IsTrue(nav.Open(ScreenId.Settings), "les autres menus restent ouverts");

            Assert.IsTrue(new ScreenNavigator().Open(ScreenId.Squad), "par défaut, l'escouade s'ouvre");
        }

        [Test]
        public void Tier_d_pause_reasons_name_motion_the_silent_sensor_and_the_covered_camera()
        {
            var expected = new Dictionary<PauseReason, string>
            {
                [PauseReason.Speed] = TextKey.PauseMotionTierD,
                [PauseReason.TrackingLost] = TextKey.PauseSensorTierD,
                [PauseReason.LowLight] = TextKey.PauseCameraTierD,
                [PauseReason.None] = TextKey.PauseManual,
            };
            foreach (KeyValuePair<PauseReason, string> pair in expected)
            {
                Assert.AreEqual(pair.Value, HudModel.PauseKeyOf(pair.Key, DeviceTier.D), pair.Key.ToString());
                foreach (DeviceTier tier in OtherTiers)
                {
                    Assert.AreEqual(HudModel.PauseKeyOf(pair.Key), HudModel.PauseKeyOf(pair.Key, tier), tier + " " + pair.Key);
                }
            }

            var french = new TextTable(Language.French);
            StringAssert.Contains("bougez", french.Get(TextKey.PauseMotionTierD));
            StringAssert.Contains("capteur", french.Get(TextKey.PauseSensorTierD));
            StringAssert.Contains("caméra", french.Get(TextKey.PauseCameraTierD));
            var english = new TextTable(Language.English);
            StringAssert.Contains("moving", english.Get(TextKey.PauseMotionTierD));
            StringAssert.Contains("sensor", english.Get(TextKey.PauseSensorTierD));
            StringAssert.Contains("camera", english.Get(TextKey.PauseCameraTierD));
        }

        [Test]
        public void The_pause_screen_shows_the_tier_d_reasons_and_other_tiers_keep_theirs()
        {
            SimRig d = InCombat(DeviceTier.D);
            d.Pose.IsTracking = false;
            d.Step();
            Assert.AreEqual(HudScreen.Pause, d.Hud.Screen);
            Assert.AreEqual(TextKey.PauseSensorTierD, d.Hud.PauseReasonKey);
            d.Pose.IsTracking = true;
            d.Pose.IsLightSufficient = false;
            d.Step();
            Assert.AreEqual(TextKey.PauseCameraTierD, d.Hud.PauseReasonKey);

            SimRig c = InCombat(DeviceTier.C);
            c.Pose.IsTracking = false;
            c.Step();
            Assert.AreEqual(TextKey.PauseTrackingLost, c.Hud.PauseReasonKey);
        }

        [Test]
        public void The_tier_d_motion_pause_shows_its_reason()
        {
            SimRig d = InCombat(DeviceTier.D);
            d.Pose.Velocity = new Vector3(5f, 0f, 0f);
            Assert.IsTrue(d.StepUntil(() => d.Hud.Screen == HudScreen.Pause, 3.1));
            Assert.AreEqual(TextKey.PauseMotionTierD, d.Hud.PauseReasonKey);
        }

        [Test]
        public void The_default_tier_keeps_the_existing_behaviour()
        {
            var rig = new SimRig(OpenRoom());
            Assert.AreNotEqual(DeviceTier.D, rig.Hud.Tier);
            Assert.Throws<ArgumentNullException>(() => TierDIntro.Text(null));
        }
    }
}
