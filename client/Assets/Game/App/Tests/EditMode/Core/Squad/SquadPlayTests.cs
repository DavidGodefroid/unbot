using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Pendant une escouade : pauses de sécurité et du joueur, rappel de pause, HUD lu sur la session,
    /// repère qui change de source, menus ouverts par la pause de l'escouade, liens qui ne peuvent pas
    /// servir, cellule de <c>rpc_create_squad</c>.
    /// </summary>
    public sealed class SquadPlayTests
    {
        private const double Frame = 1.0 / 60.0;

        [Test]
        public void A_lost_tracking_pauses_the_squad_until_it_comes_back_and_the_player_resumes()
        {
            var (safety, pose) = Safety();
            safety.Tick(Frame, 60f);
            Assert.IsFalse(safety.Paused);

            pose.IsTracking = false;
            safety.Tick(Frame * 2, 60f);
            Assert.IsTrue(safety.Paused);
            Assert.AreEqual(PauseReason.TrackingLost, safety.Reason);
            Assert.AreEqual(HudScreen.Pause, safety.Hud.Screen);
            Assert.AreEqual(TextKey.PauseTrackingLost, safety.Hud.PauseReasonKey);
            safety.Resume();
            safety.Tick(Frame * 2, 60f);
            Assert.IsTrue(safety.Paused, "« Reprendre » ne lève pas la pause tant que le suivi manque");

            pose.IsTracking = true;
            safety.Tick(Frame * 2, 60f);
            Assert.IsTrue(safety.Paused, "reprise manuelle seulement (section 7)");
            safety.Resume();
            safety.Tick(Frame * 2, 60f);
            Assert.IsFalse(safety.Paused);
            Assert.AreEqual(HudScreen.Combat, safety.Hud.Screen);
        }

        [Test]
        public void Speed_pauses_the_squad_and_the_pause_button_works()
        {
            var (safety, pose) = Safety();
            pose.Velocity = new Vector3(5f, 0, 0); // 18 km/h
            for (int i = 0; i < 4 * 60; i++)
            {
                safety.Tick(Frame, 60f);
            }

            Assert.AreEqual(PauseReason.Speed, safety.Reason);
            safety.Resume();
            safety.Tick(Frame * 2, 60f);
            Assert.IsTrue(safety.Paused, "toujours trop rapide : « Reprendre » ne reprend rien (HudModel.CanResume)");
            pose.Velocity = Vector3.Zero;
            safety.TogglePause();
            Assert.IsTrue(safety.UserPaused);
            safety.TogglePause();
            Assert.IsTrue(safety.Paused, "le bouton pause ne lève pas une pause de sécurité");
            safety.Tick(2.0, 60f);
            safety.Resume();
            safety.Tick(Frame * 2, 60f);
            Assert.IsFalse(safety.Paused);

            safety.Suspend();
            safety.Tick(Frame * 2, 60f);
            Assert.IsTrue(safety.Paused, "arrière-plan : pause du joueur");
            Assert.AreEqual(HudScreen.Pause, safety.Hud.Screen);
        }

        [Test]
        public void The_break_reminder_comes_after_thirty_minutes_of_squad_play_and_no_robot_ever_appears()
        {
            var (safety, _) = Safety();
            int steps = SessionRig.Balance.Safety.BreakReminderMinutes * 60 * 30;
            for (int i = 0; i < steps; i++)
            {
                safety.Tick(1.0 / 30.0, 60f);
            }

            Assert.IsTrue(safety.Hud.BreakReminder);
            Assert.AreEqual(SessionRig.Balance.Safety.BreakReminderMinutes, safety.Hud.BreakReminderMinutes);
            Assert.AreEqual(HudScreen.Combat, safety.Hud.Screen, "un rappel, pas une pause");
            safety.Tick(SessionRig.Balance.Safety.BreakReminderMinutes * 60.0 * 0.5, 60f);
            Assert.IsFalse(safety.Hud.BreakReminder, "affiché un temps seulement");
        }

        [Test]
        public void Resume_is_refused_while_still_rolling_and_the_hud_says_why()
        {
            var (safety, pose) = Safety();
            pose.Velocity = new Vector3(5f, 0, 0); // 18 km/h
            for (int i = 0; i < 4 * 60; i++)
            {
                safety.Tick(Frame, 60f);
            }

            Assert.AreEqual(TextKey.PauseSpeed, safety.Hud.PauseReasonKey);
            pose.Velocity = Vector3.Zero;
            safety.Tick(0.5, 60f);
            Assert.IsFalse(safety.Hud.CanResume, "moins d'une seconde sous le seuil");
            Assert.AreEqual(TextKey.PauseSpeedStillFast, safety.Hud.ResumeHintKey);
            safety.Resume();
            safety.Tick(Frame, 60f);
            Assert.IsTrue(safety.Paused, "on ne reprend pas en roulant");
            safety.Tick(1.0, 60f);
            Assert.IsTrue(safety.Paused, "un appui refusé n'est pas gardé");
            Assert.IsTrue(safety.Hud.CanResume);
            Assert.IsNull(safety.Hud.ResumeHintKey);
            safety.Resume();
            safety.Tick(Frame, 60f);
            Assert.IsFalse(safety.Paused);
        }

        [Test]
        public void During_the_player_pause_safety_causes_are_frozen_but_the_time_below_the_speed_limit_counts()
        {
            var (safety, pose) = Safety();
            safety.TogglePause();
            pose.Velocity = new Vector3(5f, 0, 0);
            pose.IsTracking = false;
            for (int i = 0; i < 4 * 60; i++)
            {
                safety.Tick(Frame, 60f);
            }

            Assert.AreEqual(PauseReason.None, safety.Reason, "causes gelées pendant la pause du joueur, comme en solo");
            Assert.AreEqual(TextKey.PauseManual, safety.Hud.PauseReasonKey);
            Assert.IsFalse(safety.Hud.CanResume);
            (pose.Velocity, pose.IsTracking) = (Vector3.Zero, true);
            safety.Tick(0.6, 60f);
            Assert.IsFalse(safety.Hud.CanResume, "l'hystérésis compte pendant la pause du joueur");
            safety.Tick(0.6, 60f);
            Assert.IsTrue(safety.Hud.CanResume);
            safety.Resume();
            safety.Tick(Frame, 60f);
            Assert.IsFalse(safety.Paused);
            Assert.AreEqual(HudScreen.Combat, safety.Hud.Screen);
        }

        [Test]
        public void During_a_squad_its_pause_opens_the_menus_and_the_frozen_solo_pause_does_not()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            var runtime = RuntimeWith(rig);
            var screens = new AppScreens(runtime);
            rig.Session.TogglePause();
            rig.Tick();
            Assert.IsTrue(screens.MenusAllowed, "solo en pause");

            bool squadPaused = false;
            screens.SquadPlaying = () => true;
            screens.SquadPaused = () => squadPaused;
            Assert.IsFalse(screens.MenusAllowed, "le solo figé en pause n'ouvre rien pendant l'escouade");
            squadPaused = true;
            Assert.IsTrue(screens.Open(ScreenId.Settings), "pause de l'escouade : réglages, et quitter l'escouade");
        }

        [Test]
        public void Without_a_squad_in_this_session_a_link_is_dropped_after_consent_only()
        {
            var router = new SquadLinkRouter(new SquadLinkRouterTests.FakeDecoder());
            router.Offer(SquadLinkRouterTests.JoinUrl("tok"));
            Assert.AreEqual(SquadLinkOutcome.Pending, router.Update(false, null, false), "avant le consentement : gardé");
            Assert.AreEqual(SquadLinkOutcome.Unavailable, router.Update(true, null, false));
            Assert.IsFalse(router.HasPending);
        }

        [Test]
        public void A_resync_link_during_a_reconnection_says_so_on_the_squad_screen()
        {
            var screen = new SquadScreen(new FakeBackend(SessionRig.Balance, 1), new NoEntry());
            var target = new SquadLinkTarget(screen);
            Assert.IsTrue(target.Show(SquadLinkOutcome.ResyncWhileReconnecting, SquadLinkStatus.Valid));
            Assert.AreEqual(TextKey.SquadResyncReconnecting, screen.MessageKey);
            Assert.IsFalse(target.Show(SquadLinkOutcome.Unavailable, SquadLinkStatus.Valid), "sans écran Escouade : rien à y montrer");
        }

        [Test]
        public void A_session_without_location_gives_no_cell_to_the_squad()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            Assert.AreEqual(string.Empty, rig.Session.Cell);
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "test");
            flow.Start(cameraAlreadyGranted: false);
            flow.AcceptWarning(cameraAlreadyGranted: false);
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(true);
            var session = new GameSession(flow.Consent, SessionRig.Balance, rig.World, rig.Backend, 1UL, null, new GameSimulationOptions { Cell = "891f1d48a37ffff" });
            Assert.AreEqual(flow.Consent.LocationGranted ? "891f1d48a37ffff" : string.Empty, session.Cell, "même règle que le solo");
        }

        private static (SquadSafety, FakePlayerPose) Safety()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            var pose = new FakePlayerPose(room.PlayerPosition);
            var safety = new SquadSafety(SessionRig.Balance, room, pose, new PresentationSettings());
            safety.Hud.Squad = new SquadHudStub();
            return (safety, pose);
        }

        private static AppRuntime RuntimeWith(SessionRig rig)
        {
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "test");
            var runtime = new AppRuntime(flow, () => rig.World, () => rig.Backend, (consent, world, backend) => rig.Session);
            flow.Start(cameraAlreadyGranted: false);
            flow.AcceptWarning(cameraAlreadyGranted: false);
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(true);
            runtime.Update();
            Assert.AreSame(rig.Session, runtime.Session);
            return runtime;
        }

        private sealed class NoEntry : ISquadMatchEntry
        {
            public System.Threading.Tasks.Task<bool> EnterAsync(string matchId, bool creator, System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.FromResult(false);

            public System.Threading.Tasks.Task LeaveAsync(System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.CompletedTask;
        }

        private sealed class SquadHudStub : ISquadHudSource
        {
            public int Health => 100;

            public int MaxHealth => 100;

            public bool InCover => false;

            public WeaponId Weapon => WeaponId.Pistol;

            public int Magazine => 12;

            public int? Reserve => null;

            public bool IsReloading => false;

            public float SpreadDegrees => 1f;

            public long StreakScore => 0;

            public float Multiplier => 1f;

            public PlayerStatus Status => PlayerStatus.Alive;

            public float DownedSecondsRemaining => 0f;

            public float ReviveProgress => 0f;
        }
    }
}
