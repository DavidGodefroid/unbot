using System;
using System.Reflection;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Boutons pause et « Reprendre », options de la session.</summary>
    public sealed class SessionControlTests
    {
        private static SessionRig InCombat()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            rig.Geometry.DetectedFloorArea = 20f;
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 5));
            return rig;
        }

        [Test]
        public void The_device_tier_is_held_during_a_game_and_released_at_the_next_scan()
        {
            // Relecture de la PR #445 : une bascule C → B en pleine partie vidait la grille.
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            rig.Tick();
            Assert.AreEqual(GameState.Scanning, rig.Sim.Phase);
            Assert.IsFalse(rig.World.TierHeld, "scan : une bascule peut s'appliquer");

            rig.Geometry.DetectedFloorArea = 20f;
            rig.Backend.QueueEncounter(new[] { RobotType.Brute });
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.Phase == GameState.Combat, 5));
            rig.Tick();
            Assert.IsTrue(rig.World.TierHeld, "partie : niveau figé");
            rig.Session.TogglePause();
            rig.TickUntil(() => false, 0.5);
            Assert.IsTrue(rig.World.TierHeld, "en pause aussi");
            rig.Session.Resume();

            Assert.IsTrue(rig.TickUntil(() => rig.Sim.Phase == GameState.Recovering, 120));
            rig.Tick();
            Assert.IsTrue(rig.World.TierHeld, "récupération : toujours figé");
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.Phase == GameState.Scanning, 70));
            rig.Tick();
            Assert.IsFalse(rig.World.TierHeld, "retour au scan : relâché");
        }

        [Test]
        public void One_press_on_resume_ends_a_pause_asked_by_the_player()
        {
            SessionRig rig = InCombat();
            rig.Session.TogglePause();
            rig.Tick();
            rig.Tick();
            Assert.AreEqual(HudScreen.Pause, rig.Session.Hud.Screen);
            Assert.AreEqual(TextKey.PauseManual, rig.Session.Hud.PauseReasonKey);
            Assert.IsTrue(rig.Session.Hud.CanResume);
            uint step = rig.Sim.StepCount;
            rig.TickUntil(() => false, 1);
            Assert.AreEqual(step, rig.Sim.StepCount, "rien n'avance en pause");
            Assert.AreEqual(0f, rig.Session.AnimationSeconds, "les robots ne s'animent pas en pause");

            rig.Session.Resume();
            rig.Tick();
            rig.Tick();
            Assert.AreEqual((float)SessionRig.Frame, rig.Session.AnimationSeconds, 1e-6f, "temps de jeu de l'image");
            Assert.IsFalse(rig.Session.UserPaused);
            Assert.AreEqual(HudScreen.Combat, rig.Session.Hud.Screen);
            Assert.Greater(rig.Sim.StepCount, step);

            // Le bouton pause bascule : un second appui reprend aussi.
            rig.Session.TogglePause();
            rig.Tick();
            rig.Session.TogglePause();
            rig.Tick();
            Assert.AreEqual(HudScreen.Combat, rig.Session.Hud.Screen);
        }

        [Test]
        public void One_press_on_resume_ends_a_safety_pause_once_its_cause_is_gone()
        {
            SessionRig rig = InCombat();
            rig.Pose.IsTracking = false;
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.State == GameState.Paused, 1));
            Assert.AreEqual(HudScreen.Pause, rig.Session.Hud.Screen);
            Assert.AreEqual(TextKey.PauseTrackingLost, rig.Session.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Session.Hud.CanResume, "suivi encore perdu : bouton désactivé");

            rig.Pose.IsTracking = true;
            rig.TickUntil(() => false, 1);
            Assert.AreEqual(GameState.Paused, rig.Sim.State, "reprise manuelle (section 7)");
            Assert.AreEqual(0f, rig.Session.AnimationSeconds, "pause de sécurité : robots figés");
            Assert.IsTrue(rig.Session.Hud.CanResume);

            int resumed = rig.Count(GameEventKind.Resumed);
            rig.Session.Resume();
            rig.Tick();
            rig.Tick();
            Assert.AreNotEqual(GameState.Paused, rig.Sim.State, "un seul appui");
            Assert.AreEqual(resumed + 1, rig.Count(GameEventKind.Resumed));
            Assert.IsFalse(rig.Session.UserPaused, "la reprise n'a pas mis le joueur en pause");
            Assert.AreEqual(HudScreen.Combat, rig.Session.Hud.Screen);
        }

        [Test]
        public void Resume_also_ends_a_safety_pause_that_came_on_top_of_a_player_pause()
        {
            SessionRig rig = InCombat();
            rig.Pose.IsTracking = false;
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.State == GameState.Paused, 1));
            rig.Session.TogglePause();
            rig.Pose.IsTracking = true;
            rig.Tick();
            rig.Session.Resume();
            rig.Tick();
            rig.Tick();
            Assert.AreNotEqual(GameState.Paused, rig.Sim.State);
            Assert.AreEqual(HudScreen.Combat, rig.Session.Hud.Screen);
        }

        [Test]
        public void The_session_does_not_change_the_options_it_receives()
        {
            var flowStore = new AppFlowTests.MemoryStore();
            var flow = new AppFlow(flowStore, "1");
            flow.Start(cameraAlreadyGranted: true);
            flow.AcceptWarning(cameraAlreadyGranted: true);
            var room = FakeWorldGeometry.LivingRoom();
            var world = new SessionRig.FakeArWorld(room, new FakePlayerPose(room.PlayerPosition));
            var options = new GameSimulationOptions { Cell = "8928308280fffff", DeviceTier = DeviceTier.C, MaxStepsPerAdvance = 3 };
            _ = new GameSession(flow.Consent, SessionRig.Balance, world, new FakeBackend(SessionRig.Balance, 3), 1UL, null, options);
            Assert.AreEqual("8928308280fffff", options.Cell);
            Assert.AreEqual(DeviceTier.C, options.DeviceTier);
            Assert.AreEqual(3, options.MaxStepsPerAdvance);
        }

        [Test]
        public void Copied_options_carry_every_public_property()
        {
            using var source = new CancellationTokenSource();
            var options = new GameSimulationOptions
            {
                LocalPlayerId = "p",
                Cell = "c",
                DeviceTier = DeviceTier.B,
                TotalXp = 12,
                BestStreakScore = 34,
                MaxStepsPerAdvance = 2,
                BackendTimeoutSeconds = 5.5,
                SpawnRetrySeconds = 1.5,
                RedeliveryRetrySeconds = 3.5,
                RedeliveryRetries = 7,
                Robots = new RobotSystemOptions(),
                CancellationToken = source.Token,
            };
            GameSimulationOptions copy = GameSession.CopyOptions(options);
            Assert.AreNotSame(options, copy);
            foreach (PropertyInfo property in typeof(GameSimulationOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                object expected = property.GetValue(options);
                Assert.AreEqual(expected, property.GetValue(copy), property.Name);
                Assert.AreNotEqual(expected, property.GetValue(new GameSimulationOptions()), $"{property.Name} : valeur de test égale au défaut");
            }
        }
    }
}
