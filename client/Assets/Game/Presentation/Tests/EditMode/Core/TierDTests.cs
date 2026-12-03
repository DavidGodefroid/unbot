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
            rig.Hud.TierState.SetTier(tier);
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
                rig.Hud.TierState.SetTier(tier);
                rig.Step();
                Assert.IsTrue(rig.Sim.InCover);
                Assert.IsTrue(rig.Hud.InCover, tier.ToString());
            }

            var d = new SimRig(OpenRoom());
            d.Hud.TierState.SetTier(DeviceTier.D);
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
        public void At_tier_d_the_squad_screen_only_explains_that_the_squad_is_unavailable()
        {
            foreach (DeviceTier tier in OtherTiers)
            {
                var other = new TierState();
                other.SetTier(tier);
                Assert.IsNull(other.SquadExplanationKey(squadPossible: true), tier + " : actions de l'écran");
                Assert.AreEqual(TextKey.SquadOffline, other.SquadExplanationKey(squadPossible: false), tier + " : hors connexion, comme avant");
            }

            var d = new TierState();
            d.SetTier(DeviceTier.D);
            Assert.AreEqual(TextKey.SquadUnavailableTierD, d.SquadExplanationKey(squadPossible: true), "ni création ni jonction");
            Assert.AreEqual(TextKey.SquadUnavailableTierD, d.SquadExplanationKey(squadPossible: false), "lien ouvert sans escouade : même explication");
            Assert.IsTrue(new ScreenNavigator().Open(ScreenId.Squad), "l'écran s'ouvre, pour afficher l'explication");
            Assert.AreEqual("L'escouade n'est pas disponible sur ce téléphone.", new TextTable(Language.French).Get(TextKey.SquadUnavailableTierD));
            Assert.AreEqual("Squads are not available on this phone.", new TextTable(Language.English).Get(TextKey.SquadUnavailableTierD));
        }

        [Test]
        public void One_tier_state_sets_the_tier_for_the_hud_and_the_squad_screen()
        {
            var shared = new TierState();
            var rig = new SimRig(OpenRoom());
            rig.Hud.TierState = shared;
            shared.SetTier(DeviceTier.D);
            rig.Step();
            Assert.AreEqual(DeviceTier.D, rig.Hud.Tier);
            Assert.IsFalse(rig.Hud.InCover);
            Assert.AreEqual(TextKey.SquadUnavailableTierD, shared.SquadExplanationKey(true));
            Assert.Throws<ArgumentNullException>(() => rig.Hud.TierState = null);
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
        public void At_tier_d_resuming_waits_for_the_still_signal_and_shows_the_hint_meanwhile()
        {
            // Niveau D : vitesse toujours nulle ; le mouvement vient du détecteur de l'appli.
            SimRig d = InCombat(DeviceTier.D);
            Assert.AreEqual(Vector3.Zero, d.Pose.Velocity);
            d.Hud.SetStill(false);
            d.UserPaused = true;
            d.StepUntil(() => false, HudModel.ResumeSettleSeconds + 0.5);
            Assert.AreEqual(HudScreen.Pause, d.Hud.Screen);
            Assert.IsFalse(d.Hud.CanResume, "mouvement signalé : pas de reprise, même à vitesse nulle");
            Assert.AreEqual(TextKey.PauseSpeedStillFast, d.Hud.ResumeHintKey);

            d.Hud.SetStill(true);
            d.Step();
            Assert.IsTrue(d.Hud.CanResume, "immobile depuis still_s : reprise permise");
            Assert.IsNull(d.Hud.ResumeHintKey);

            d.Hud.SetStill(false);
            d.Step();
            Assert.IsFalse(d.Hud.CanResume, "le joueur rebouge : de nouveau refusée");

            // Capteur revenu, mais toujours en mouvement : pas de reprise.
            d.UserPaused = false;
            d.Pose.IsTracking = false;
            d.Step();
            d.Pose.IsTracking = true;
            d.Step();
            Assert.AreEqual(HudScreen.Pause, d.Hud.Screen);
            Assert.IsFalse(d.Hud.CanResume);
            Assert.AreEqual(TextKey.PauseSpeedStillFast, d.Hud.ResumeHintKey);
            d.Hud.SetStill(true);
            d.Step();
            Assert.IsTrue(d.Hud.CanResume);
        }

        [Test]
        public void The_still_signal_changes_nothing_at_other_tiers()
        {
            foreach (DeviceTier tier in OtherTiers)
            {
                SimRig rig = InCombat(tier);
                rig.Hud.SetStill(false);
                rig.UserPaused = true;
                rig.Step();
                Assert.IsTrue(rig.Hud.CanResume, tier + " : vitesse nulle, reprise permise comme avant");
                Assert.IsNull(rig.Hud.ResumeHintKey, tier.ToString());
            }
        }

        [Test]
        public void The_motion_pause_of_tier_d_reads_as_motion()
        {
            // Correspondance décidée par l'orchestrateur : mouvement → PauseReason.Speed.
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
