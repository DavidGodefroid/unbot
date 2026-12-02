using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Écrans de menu et écran Démarrage dans le flux de l'application.</summary>
    public sealed class AppScreensTests
    {
        private static readonly ScreenId[] Menus = Enum.GetValues(typeof(ScreenId)).Cast<ScreenId>().Where(s => s != ScreenId.None).ToArray();

        private sealed class Cues : IFeedbackOutput
        {
            public List<FeedbackCue> Played { get; } = new List<FeedbackCue>();

            public void Play(in FeedbackCue cue) => Played.Add(cue);
        }

        private static (AppFlow Flow, AppRuntime Runtime, FakePlayerPose Pose) Runtime(IBackend backend, IBackend offline = null, ConnectionScreen connection = null)
        {
            var room = FakeWorldGeometry.LivingRoom();
            room.DetectedFloorArea = 20f;
            var pose = new FakePlayerPose(room.PlayerPosition);
            room.Follow(pose);
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "1.0.0");
            var runtime = new AppRuntime(flow, () => new SessionRig.FakeArWorld(room, pose), () => backend,
                (consent, world, b) => new GameSession(consent, SessionRig.Balance, world, b, 1UL));
            if (connection != null)
            {
                runtime.UseConnection(connection, () => offline);
            }

            return (flow, runtime, pose);
        }

        private static void Consent(AppFlow flow)
        {
            flow.Start(cameraAlreadyGranted: false);
            flow.AcceptWarning(cameraAlreadyGranted: false);
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(true);
        }

        [Test]
        public void Before_the_session_only_settings_account_privacy_and_licences_are_reachable_and_in_combat_none()
        {
            ScreenId[] outOfSession = { ScreenId.Settings, ScreenId.Account, ScreenId.DeleteAccount, ScreenId.Privacy, ScreenId.Credits };
            var (flow, runtime, _) = Runtime(new FakeBackend(SessionRig.Balance, 3));
            var screens = new AppScreens(runtime);
            void OnlySettings(string when)
            {
                Assert.IsFalse(screens.MenusAllowed, when);
                foreach (ScreenId screen in Menus.Except(outOfSession))
                {
                    Assert.IsFalse(screens.Open(screen), $"{when} : {screen}");
                }

                // ADR 0009 point 2 : Réglages, Compte (suppression comprise), Confidentialité, Licences.
                Assert.IsTrue(screens.Open(ScreenId.Settings) && screens.Open(ScreenId.Account) && screens.Open(ScreenId.DeleteAccount), when);
                screens.Back();
                screens.Back();
                Assert.IsTrue(screens.Open(ScreenId.Privacy), when);
                screens.Back();
                Assert.IsTrue(screens.Open(ScreenId.Credits), when);
                screens.Update();
                Assert.AreEqual(ScreenId.Credits, screens.Current, $"{when} : reste ouvert sans session");
                screens.Back();
                screens.Back();
                Assert.AreEqual(ScreenId.None, screens.Current, when);
            }

            OnlySettings("démarrage");
            flow.Start(cameraAlreadyGranted: false);
            OnlySettings("avertissement");
            flow.AcceptWarning(cameraAlreadyGranted: false);
            OnlySettings("permissions");
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(false);
            OnlySettings("caméra refusée");
            flow.OnResumedFromSettings(cameraGranted: true);
            OnlySettings("monde pas encore prêt");

            Assert.IsTrue(screens.Open(ScreenId.Settings));
            GameSession session = runtime.Update();
            session.Tick(0.1, default, SessionRig.Portrait);
            screens.Update();
            Assert.AreEqual(ScreenId.None, screens.Current, "la session lancée ferme les réglages");
            foreach (ScreenId screen in Menus)
            {
                Assert.IsFalse(screens.Open(screen), $"combat, sans pause : {screen}");
            }

            session.TogglePause();
            session.Tick(0.1, default, SessionRig.Portrait);
            Assert.IsTrue(screens.Open(ScreenId.Settings));
            Assert.IsTrue(screens.Open(ScreenId.Account));
            Assert.IsTrue(screens.Open(ScreenId.DeleteAccount));
            screens.Back();
            Assert.AreEqual(ScreenId.Account, screens.Current);

            session.Resume();
            session.Tick(0.1, default, SessionRig.Portrait);
            screens.Update();
            Assert.AreEqual(ScreenId.None, screens.Current, "la reprise ferme les menus");
            Assert.IsFalse(screens.Open(ScreenId.Profile));
        }

        [Test]
        public void The_session_waits_for_the_connection_and_uses_the_offline_backend_once_chosen()
        {
            var server = new FakeBackend(SessionRig.Balance, 3) { Mode = FakeBackendMode.Offline };
            var offline = new FakeBackend(SessionRig.Balance, 4) { Mode = FakeBackendMode.Offline };
            var (flow, runtime, _) = Runtime(server, offline, new ConnectionScreen(new PresentationSettings()));
            Assert.IsFalse(runtime.ShowsConnection);
            Consent(flow);
            Assert.AreEqual(ConnectionState.OfflineOffer, runtime.Connection.State, "connexion lancée au consentement seulement");
            Assert.IsTrue(runtime.ShowsConnection);
            Assert.IsNull(runtime.Update(1f), "monde prêt, connexion non résolue : pas de session");

            runtime.Connection.ChooseOffline();
            GameSession session = runtime.Update(0f);
            Assert.IsNotNull(session);
            Assert.AreSame(offline, runtime.Backend);
            Assert.IsFalse(runtime.ShowsConnection);
            Assert.IsNull(runtime.Profile);
            Assert.Throws<InvalidOperationException>(() => runtime.UseConnection(new ConnectionScreen(new PresentationSettings()), () => offline));
        }

        [Test]
        public void Online_the_profile_is_kept_for_the_session()
        {
            var server = new FakeBackend(SessionRig.Balance, 3, totalXp: 1000);
            var (flow, runtime, _) = Runtime(server, null, new ConnectionScreen(new PresentationSettings()));
            Consent(flow);
            Assert.AreEqual(ConnectionState.Online, runtime.Connection.State);
            Assert.AreEqual(1000, runtime.Profile.Xp);
            Assert.IsNotNull(runtime.Update(0f));
            Assert.AreSame(server, runtime.Backend);
        }

        [Test]
        public void The_session_drives_the_complete_hud_and_routes_sounds_and_haptics()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            rig.Geometry.DetectedFloorArea = 20f;
            var cues = new Cues();
            rig.Session.Feedback = new FeedbackRouter(SessionRig.Balance.Robots, SessionRig.Balance.Safety, new PlayerSettings(), cues);
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            Assert.IsTrue(rig.TickUntil(() => rig.Session.Combat.RobotsLeft == 1, 5));
            Assert.AreEqual(1, rig.Session.Combat.Wave);
            Assert.IsTrue(rig.TickUntil(() => cues.Played.Any(c => c.Sound == SoundCue.RobotShot), 40));
            Assert.IsTrue(cues.Played.Any(c => c.Sound == SoundCue.RobotAim && c.Seconds > 0f));

            // Chargeur plein : un tir d'abord, sinon le rechargement ne part pas.
            rig.Tick(new RawInput(fireDown: true, firePressedThisFrame: true));
            rig.TickUntil(() => false, 0.5);
            Assert.IsTrue(cues.Played.Any(c => c.Sound == SoundCue.PistolShot && c.Haptic == HapticPattern.Light));
            rig.Tick(new RawInput(reloadPressed: true));
            Assert.IsTrue(rig.TickUntil(() => cues.Played.Any(c => c.Sound == SoundCue.Reload), 1), "le rechargement se lit dans l'état");
            Assert.AreEqual(0, rig.Session.Streak.StreakKills);
            new SilentFeedbackOutput().Play(default);
        }
    }
}
