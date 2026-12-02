using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Panneaux du HUD hors combat : pause, récupération, espace insuffisant, rappel de pause.</summary>
    public sealed class HudStateTests
    {
        private static FakeWorldGeometry OpenRoom()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f);
            room.PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f);
            return room;
        }

        [Test]
        public void A_safety_pause_shows_its_reason_and_can_only_be_resumed_once_its_cause_is_gone()
        {
            var rig = new SimRig(OpenRoom());
            rig.StepUntil(() => rig.Sim.Phase == GameState.Combat, 5);
            rig.Pose.IsTracking = false;
            rig.Step();
            Assert.AreEqual(HudScreen.Pause, rig.Hud.Screen);
            Assert.AreEqual(TextKey.PauseTrackingLost, rig.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Hud.CanResume);

            rig.Pose.IsTracking = true;
            rig.Pose.IsLightSufficient = false;
            rig.Step();
            Assert.AreEqual(TextKey.PauseLowLight, rig.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Hud.CanResume);

            rig.Pose.IsLightSufficient = true;
            rig.Step();
            Assert.AreEqual(HudScreen.Pause, rig.Hud.Screen, "reprise manuelle seulement");
            Assert.IsTrue(rig.Hud.CanResume);
            rig.Step(new PlayerInput(resume: true));
            Assert.AreEqual(HudScreen.Combat, rig.Hud.Screen);
            Assert.IsNull(rig.Hud.PauseReasonKey);

            // 15 km/h pendant 3 s.
            rig.Pose.Velocity = new Vector3(5f, 0f, 0f);
            Assert.IsTrue(rig.StepUntil(() => rig.Hud.Screen == HudScreen.Pause, 3.1));
            Assert.AreEqual(TextKey.PauseSpeed, rig.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Hud.CanResume, "encore au-dessus du seuil : reprendre ferait repartir en roulant");
            Assert.AreEqual(TextKey.PauseSpeedStillFast, rig.Hud.ResumeHintKey);
            rig.Pose.Velocity = Vector3.Zero;
            rig.Step();
            Assert.IsTrue(rig.Hud.CanResume, "arrêté : reprise manuelle permise");
            Assert.IsNull(rig.Hud.ResumeHintKey);
        }

        [Test]
        public void The_pause_button_shows_the_pause_screen_without_a_safety_reason()
        {
            var rig = new SimRig(OpenRoom());
            rig.UserPaused = true;
            rig.Step();
            Assert.AreEqual(HudScreen.Pause, rig.Hud.Screen);
            Assert.AreEqual(TextKey.PauseManual, rig.Hud.PauseReasonKey);
            Assert.IsTrue(rig.Hud.CanResume);
            rig.UserPaused = false;
            rig.Step();
            Assert.AreEqual(HudScreen.Scan, rig.Hud.Screen);
        }

        [Test]
        public void Death_shows_the_recovery_countdown_and_the_score_of_the_streak()
        {
            var rig = new SimRig(OpenRoom());
            rig.Backend.QueueEncounter(new[] { RobotType.Brute });
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Recovering, 120));
            Assert.AreEqual(HudScreen.Recovery, rig.Hud.Screen);
            Assert.AreEqual(0, rig.Hud.Health);
            Assert.AreEqual(0f, rig.Hud.HealthFraction);
            Assert.AreEqual((int)SimRig.Balance.Player.SoloRecoverySeconds, rig.Hud.RecoverySeconds);
            Assert.AreEqual(0, rig.Hud.LastStreakScore);
            Assert.IsFalse(rig.Hud.LastStreakUnrecorded);

            rig.StepUntil(() => false, 0.5);
            Assert.AreEqual(60, rig.Hud.RecoverySeconds, "59,5 s s'affichent 60");
            rig.StepUntil(() => false, 0.6);
            Assert.AreEqual(59, rig.Hud.RecoverySeconds);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Scanning, 60));
            Assert.AreEqual(0, rig.Hud.RecoverySeconds);
            Assert.AreEqual(HudScreen.Scan, rig.Hud.Screen);
        }

        [Test]
        public void A_room_too_small_for_any_spawn_point_asks_the_player_to_move()
        {
            // 2,2 × 2,2 m entre quatre murs : assez de sol pour finir le scan, aucun point à 3 m du joueur.
            var room = new FakeWorldGeometry(-1.1f, -1.1f, 1.1f, 1.1f);
            room.AddWalls(2.5f);
            room.PlayerPosition = new Vector3(0f, 1.6f, 0f);
            var rig = new SimRig(room);
            Assert.IsFalse(rig.Hud.NoRoom);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Placing, 5));
            Assert.IsTrue(rig.Hud.NoRoom);
            Assert.AreEqual(1, rig.Log.Count(e => e.Kind == GameEventKind.NoRoomToSpawn));
        }

        [Test]
        public void The_break_reminder_is_shown_for_its_duration_then_hidden()
        {
            BalanceConfig oneMinute = SimRig.LoadBalance((file, text) => file == BalanceLoader.SafetyFile
                ? text.Replace("\"break_reminder_minutes\": 30", "\"break_reminder_minutes\": 1")
                : text);
            Assert.AreEqual(1, oneMinute.Safety.BreakReminderMinutes);
            var rig = new SimRig(OpenRoom(), config: oneMinute);
            rig.Geometry.DetectedFloorArea = 0f;
            rig.StepUntil(() => false, 59.9);
            Assert.IsFalse(rig.Hud.BreakReminder);
            rig.StepUntil(() => rig.Hud.BreakReminder, 0.2);
            Assert.IsTrue(rig.Hud.BreakReminder);
            Assert.AreEqual(1, rig.Hud.BreakReminderMinutes);
            rig.StepUntil(() => false, rig.Settings.BreakReminderSeconds - 0.5);
            Assert.IsTrue(rig.Hud.BreakReminder);
            rig.StepUntil(() => false, 0.6);
            Assert.IsFalse(rig.Hud.BreakReminder);
        }
    }
}
