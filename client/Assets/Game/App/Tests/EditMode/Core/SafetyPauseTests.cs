using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>
    /// Pauses de sécurité de la section 7, de l'entrée à la sortie, sur la session complète
    /// (simulation, HUD, boutons) : aucune reprise involontaire.
    /// </summary>
    public sealed class SafetyPauseTests
    {
        /// <summary>18 km/h, au-dessus du seuil de 15 km/h de <c>balance/safety.json</c>.</summary>
        private static readonly Vector3 Running = new Vector3(5f, 0f, 0f);

        private static SessionRig InCombat()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            rig.Geometry.DetectedFloorArea = 20f;
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 5));
            return rig;
        }

        private static SessionRig PausedForSpeed()
        {
            SessionRig rig = InCombat();
            rig.Pose.Velocity = Running;
            Assert.IsFalse(rig.TickUntil(() => rig.Sim.State == GameState.Paused, 2.9), "pas avant 3 s");
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.State == GameState.Paused, 0.2));
            Assert.AreEqual(PauseReason.Speed, rig.Sim.PauseReason);
            return rig;
        }

        [Test]
        public void Speed_pause_cannot_be_resumed_while_still_too_fast_and_an_early_press_is_not_kept()
        {
            SessionRig rig = PausedForSpeed();
            rig.Tick();
            Assert.AreEqual(HudScreen.Pause, rig.Session.Hud.Screen);
            Assert.AreEqual(TextKey.PauseSpeed, rig.Session.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Session.Hud.CanResume, "encore à 18 km/h : bouton désactivé");
            Assert.AreEqual(TextKey.PauseSpeedStillFast, rig.Session.Hud.ResumeHintKey);

            // Appui quand même (double appui, bouton mal désactivé) : rien ne reprend, ni tout de suite
            // ni quand le joueur s'arrête ensuite.
            rig.Session.Resume();
            rig.TickUntil(() => false, 0.5);
            rig.Pose.Velocity = Vector3.Zero;
            rig.TickUntil(() => false, 2);
            Assert.AreEqual(GameState.Paused, rig.Sim.State, "reprise manuelle seulement (section 7)");
            Assert.IsTrue(rig.Session.Hud.CanResume);
            Assert.IsNull(rig.Session.Hud.ResumeHintKey);

            int resumed = rig.Count(GameEventKind.Resumed);
            rig.Session.Resume();
            rig.Tick();
            rig.Tick();
            Assert.AreNotEqual(GameState.Paused, rig.Sim.State);
            Assert.AreEqual(resumed + 1, rig.Count(GameEventKind.Resumed));
        }

        [Test]
        public void A_short_tracking_loss_while_still_driving_never_lets_the_player_resume()
        {
            // Relecture de la PR #445 : 21,6 km/h, suivi coupé 0,5 s puis rétabli.
            SessionRig rig = InCombat();
            rig.Pose.Velocity = new Vector3(6f, 0f, 0f);
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.State == GameState.Paused, 3.2));
            rig.Pose.IsTracking = false;
            rig.TickUntil(() => false, 0.5);
            rig.Pose.IsTracking = true;
            for (int n = 0; n < 5 * 60; n++)
            {
                rig.Tick();
                Assert.IsFalse(rig.Session.Hud.CanResume, "toujours à 21,6 km/h");
                rig.Session.Resume();
            }

            rig.TickUntil(() => false, 0.5);
            Assert.AreEqual(GameState.Paused, rig.Sim.State, "aucun appui n'a repris la partie");
        }

        [Test]
        public void A_player_pause_taken_while_driving_can_be_lifted_once_stopped_for_a_second()
        {
            SessionRig rig = InCombat();
            rig.Pose.Velocity = Running;
            rig.Tick();
            rig.Session.TogglePause();
            rig.TickUntil(() => false, 1);
            Assert.IsFalse(rig.Session.Hud.CanResume, "en roulant : bouton désactivé");
            rig.Pose.Velocity = Vector3.Zero;
            Assert.IsFalse(rig.TickUntil(() => rig.Session.Hud.CanResume, HudModel.ResumeSettleSeconds - 0.1));
            Assert.IsTrue(rig.TickUntil(() => rig.Session.Hud.CanResume, 0.2), "le temps compte aussi pendant la pause du joueur");
        }

        [Test]
        public void The_pause_button_never_lifts_a_safety_pause()
        {
            SessionRig rig = PausedForSpeed();
            rig.Pose.Velocity = Vector3.Zero;
            rig.Tick();
            rig.Session.TogglePause();
            rig.Tick();
            rig.Session.TogglePause();
            rig.TickUntil(() => false, 1);
            Assert.IsFalse(rig.Session.UserPaused);
            Assert.AreEqual(GameState.Paused, rig.Sim.State, "deux appuis sur pause : toujours en pause de sécurité");
            Assert.AreEqual(HudScreen.Pause, rig.Session.Hud.Screen);
        }

        [TestCase(false, true, TextKey.PauseTrackingLost)]
        [TestCase(true, false, TextKey.PauseLowLight)]
        public void Tracking_and_light_pauses_go_from_entry_to_a_single_manual_exit(bool tracking, bool light, string reasonKey)
        {
            SessionRig rig = InCombat();
            rig.Pose.IsTracking = tracking;
            rig.Pose.IsLightSufficient = light;
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.State == GameState.Paused, 1.0 / 30.0 + 0.02), "dès le premier pas");
            rig.Tick();
            Assert.AreEqual(reasonKey, rig.Session.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Session.Hud.CanResume);
            Assert.AreEqual(0f, rig.Session.AnimationSeconds, "robots figés");
            uint robotsStep = rig.Sim.StepCount;
            rig.Session.Resume();
            rig.TickUntil(() => false, 1);
            Assert.AreEqual(GameState.Paused, rig.Sim.State, "appui pendant la cause : ignoré");

            rig.Pose.IsTracking = true;
            rig.Pose.IsLightSufficient = true;
            rig.TickUntil(() => false, 3);
            Assert.AreEqual(GameState.Paused, rig.Sim.State, "la cause cesse : pas de reprise d'elle-même");
            Assert.Greater(rig.Sim.StepCount, robotsStep, "les pas comptent, en pause");
            rig.Session.Resume();
            rig.Tick();
            rig.Tick();
            Assert.AreNotEqual(GameState.Paused, rig.Sim.State);
            Assert.AreNotEqual(HudScreen.Pause, rig.Session.Hud.Screen);
        }

        [Test]
        public void Going_to_the_background_pauses_until_the_player_resumes()
        {
            SessionRig rig = InCombat();
            rig.Session.Suspend();
            uint step = rig.Sim.StepCount;
            rig.TickUntil(() => false, 5);
            Assert.AreEqual(step, rig.Sim.StepCount, "rien n'avance en arrière-plan ni au retour");
            Assert.AreEqual(HudScreen.Pause, rig.Session.Hud.Screen);
            rig.Session.Suspend();
            Assert.IsTrue(rig.Session.UserPaused, "un second passage en arrière-plan ne reprend pas");
            rig.Session.Resume();
            rig.Tick();
            rig.Tick();
            Assert.Greater(rig.Sim.StepCount, step);
            Assert.AreNotEqual(HudScreen.Pause, rig.Session.Hud.Screen);
        }

        [Test]
        public void The_break_reminder_is_shown_after_thirty_minutes_of_play()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            int frames = 0;
            while (!rig.Session.Hud.BreakReminder && frames < (31 * 60 * 30))
            {
                rig.Session.Tick(1.0 / 30.0, default, SessionRig.Portrait);
                frames++;
            }

            Assert.IsTrue(rig.Session.Hud.BreakReminder);
            Assert.AreEqual(30, rig.Session.Hud.BreakReminderMinutes);
            Assert.AreEqual(30 * 60 * 30, frames, 1, "à 30 min de jeu, pas avant");
            Assert.AreEqual(1, rig.Count(GameEventKind.BreakReminder));
        }
    }
}
