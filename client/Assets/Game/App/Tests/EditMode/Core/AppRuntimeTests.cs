using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Rien ne démarre avant le consentement : ni le rig AR (dont la session demande la
    /// caméra elle-même sur Android), ni le backend (authentification, appels réseau).</summary>
    public sealed class AppRuntimeTests
    {
        private sealed class Spies
        {
            public readonly SessionRig.FakeArWorld World;
            public readonly FakeBackend Backend = new FakeBackend(SessionRig.Balance, 7);
            public readonly List<string> Calls = new List<string>();
            public bool Ready;

            public Spies()
            {
                var room = FakeWorldGeometry.LivingRoom();
                World = new SessionRig.FakeArWorld(room, new FakePlayerPose(room.PlayerPosition), () => Ready);
            }

            public AppRuntime Runtime(AppFlow flow)
            {
                return new AppRuntime(
                    flow,
                    () =>
                    {
                        Calls.Add("world");
                        return World;
                    },
                    () =>
                    {
                        Calls.Add("backend");
                        return Backend;
                    },
                    (consent, world, backend) =>
                    {
                        Calls.Add("session");
                        Assert.AreSame(World, world);
                        Assert.AreSame(Backend, backend);
                        return new GameSession(consent, SessionRig.Balance, world, backend, 1UL);
                    });
            }
        }

        [Test]
        public void Nothing_starts_before_the_warning_is_accepted_and_the_camera_granted()
        {
            var spies = new Spies();
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "1.0.0");
            AppRuntime runtime = spies.Runtime(flow);
            void NothingYet(string when)
            {
                CollectionAssert.IsEmpty(spies.Calls, when);
                Assert.IsNull(runtime.World, when);
                Assert.IsNull(runtime.Backend, when);
                Assert.IsNull(runtime.Update(), when);
                Assert.IsFalse(runtime.WaitingForWorld, when);
            }

            NothingYet("démarrage");
            flow.Start(cameraAlreadyGranted: false);
            NothingYet("avertissement");
            flow.AcceptWarning(cameraAlreadyGranted: false);
            NothingYet("explication de la caméra");
            flow.ConfirmCameraExplanation();
            NothingYet("demande système en cours");
            flow.OnCameraPermission(false);
            NothingYet("caméra refusée");
            flow.OnResumedFromSettings(cameraGranted: false);
            NothingYet("retour des réglages sans la caméra");

            flow.OnResumedFromSettings(cameraGranted: true);
            CollectionAssert.AreEqual(new[] { "world", "backend" }, spies.Calls, "monde et backend, une fois, au consentement");
            Assert.IsTrue(runtime.WaitingForWorld, "écran de scan tant que le monde n'est pas prêt");
            Assert.IsNull(runtime.Update());
            Assert.IsNull(runtime.Update());

            spies.Ready = true;
            GameSession session = runtime.Update();
            Assert.IsNotNull(session);
            Assert.AreSame(session, runtime.Update());
            Assert.IsFalse(runtime.WaitingForWorld);
            CollectionAssert.AreEqual(new[] { "world", "backend", "session" }, spies.Calls);
        }

        [Test]
        public void A_later_launch_with_the_warning_accepted_and_the_camera_granted_starts_at_once_and_only_once()
        {
            var store = new AppFlowTests.MemoryStore();
            store.Write(AppFlow.AcceptedWarningKey, "1.0.0");
            var spies = new Spies { Ready = true };
            var flow = new AppFlow(store, "1.0.0");
            AppRuntime runtime = spies.Runtime(flow);
            CollectionAssert.IsEmpty(spies.Calls);
            flow.Start(cameraAlreadyGranted: true);
            CollectionAssert.AreEqual(new[] { "world", "backend" }, spies.Calls);
            Assert.IsNotNull(runtime.Update());
            flow.OnResumedFromSettings(cameraGranted: true);
            CollectionAssert.AreEqual(new[] { "world", "backend", "session" }, spies.Calls);
        }

        [Test]
        public void A_new_version_shows_the_warning_again_before_anything_starts()
        {
            var store = new AppFlowTests.MemoryStore();
            store.Write(AppFlow.AcceptedWarningKey, "1.0.0");
            var spies = new Spies();
            var flow = new AppFlow(store, "1.1.0");
            spies.Runtime(flow);
            flow.Start(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Warning, flow.Stage);
            CollectionAssert.IsEmpty(spies.Calls);
            flow.AcceptWarning(cameraAlreadyGranted: true);
            CollectionAssert.AreEqual(new[] { "world", "backend" }, spies.Calls);
        }

        [Test]
        public void The_m2_test_backend_is_the_default_until_a_nakama_configuration_is_present()
        {
            Assert.AreEqual(BackendChoice.M2Test, AppRuntime.ChooseBackend(hasNakamaConfig: false, m2TestMode: false));
            Assert.AreEqual(BackendChoice.M2Test, AppRuntime.ChooseBackend(hasNakamaConfig: false, m2TestMode: true));
            Assert.AreEqual(BackendChoice.M2Test, AppRuntime.ChooseBackend(hasNakamaConfig: true, m2TestMode: true));
            Assert.AreEqual(BackendChoice.Nakama, AppRuntime.ChooseBackend(hasNakamaConfig: true, m2TestMode: false));
        }
    }
}
