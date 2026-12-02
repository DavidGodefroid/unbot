using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Game.App.Tests
{
    public sealed class AppFlowTests
    {
        [Test]
        public void First_launch_shows_the_warning_then_the_camera_explanation_and_plays_once_granted()
        {
            var store = new MemoryStore();
            var flow = new AppFlow(store, "0.2.0");
            var stages = new List<AppStage>();
            flow.StageChanged += stages.Add;
            Assert.AreEqual(AppStage.Boot, flow.Stage);
            Assert.IsNull(flow.Consent);

            flow.Start(cameraAlreadyGranted: false);
            Assert.AreEqual(AppStage.Warning, flow.Stage);
            Assert.Throws<InvalidOperationException>(() => flow.OnCameraPermission(true), "pas de caméra avant l'avertissement");

            flow.AcceptWarning(cameraAlreadyGranted: false);
            Assert.AreEqual("0.2.0", store.Values[AppFlow.AcceptedWarningKey]);
            Assert.AreEqual(AppStage.Permissions, flow.Stage);
            Assert.IsFalse(flow.ShouldRequestCamera, "l'explication d'abord, la demande système ensuite");
            flow.ConfirmCameraExplanation();
            Assert.IsTrue(flow.ShouldRequestCamera);
            Assert.IsNull(flow.Consent);

            flow.OnCameraPermission(true);
            Assert.AreEqual(AppStage.Playing, flow.Stage);
            Assert.IsFalse(flow.ShouldRequestCamera);
            Assert.AreEqual("0.2.0", flow.Consent.WarningVersion);
            Assert.IsFalse(flow.Consent.LocationGranted, "M2 : pas de localisation, cellule vide");
            CollectionAssert.AreEqual(new[] { AppStage.Warning, AppStage.Permissions, AppStage.Playing }, stages);
        }

        [Test]
        public void A_refused_camera_blocks_until_it_is_granted_from_the_settings()
        {
            var flow = new AppFlow(new MemoryStore(), "1");
            flow.Start(false);
            flow.AcceptWarning(false);
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(false);
            Assert.AreEqual(AppStage.CameraDenied, flow.Stage);
            Assert.IsNull(flow.Consent);

            flow.OnResumedFromSettings(cameraGranted: false);
            Assert.AreEqual(AppStage.CameraDenied, flow.Stage);
            flow.OnResumedFromSettings(cameraGranted: true);
            Assert.AreEqual(AppStage.Playing, flow.Stage);
            Assert.IsNotNull(flow.Consent);
        }

        [Test]
        public void A_dismissed_camera_request_returns_to_the_explanation_without_consent()
        {
            var flow = new AppFlow(new MemoryStore(), "1");
            var stages = new List<AppStage>();
            flow.Start(false);
            flow.AcceptWarning(false);
            flow.StageChanged += stages.Add;
            flow.ConfirmCameraExplanation();
            flow.OnCameraRequestDismissed();
            Assert.AreEqual(AppStage.Permissions, flow.Stage);
            Assert.IsFalse(flow.ShouldRequestCamera);
            Assert.IsNull(flow.Consent);
            CollectionAssert.AreEqual(new[] { AppStage.Permissions }, stages, "l'écran d'explication est remontré");

            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(true);
            Assert.AreEqual(AppStage.Playing, flow.Stage);
            Assert.Throws<InvalidOperationException>(() => flow.OnCameraRequestDismissed());
        }

        [Test]
        public void The_warning_is_skipped_for_the_accepted_version_and_shown_again_after_an_update()
        {
            var store = new MemoryStore();
            AcceptedBefore(store, "1.0.0");
            var same = new AppFlow(store, "1.0.0");
            same.Start(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Playing, same.Stage);

            var updated = new AppFlow(store, "1.1.0");
            updated.Start(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Warning, updated.Stage, "camera déjà accordée : l'avertissement passe quand même d'abord");
            Assert.IsNull(updated.Consent);
            updated.AcceptWarning(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Playing, updated.Stage);
            Assert.AreEqual("1.1.0", store.Values[AppFlow.AcceptedWarningKey]);
        }

        /// <summary>Un lancement précédent a accepté l'avertissement actuel avec cette version de l'application.</summary>
        internal static void AcceptedBefore(MemoryStore store, string appVersion)
        {
            store.Write(AppFlow.AcceptedWarningKey, appVersion);
            store.Write(AppFlow.AcceptedWarningContentKey, Game.Presentation.SafetyWarning.ContentHash());
        }

        [Test]
        public void The_warning_content_version_is_the_hash_of_its_texts()
        {
            // Relecture de la PR #445 : versionné à la main, un texte corrigé sans changer la
            // version n'était pas remontré. L'empreinte des textes change d'elle-même.
            var store = new MemoryStore();
            var flow = new AppFlow(store, "1.0.0");
            flow.Start(cameraAlreadyGranted: true);
            flow.AcceptWarning(cameraAlreadyGranted: true);
            Assert.AreEqual(Game.Presentation.SafetyWarning.ContentHash(), store.Values[AppFlow.AcceptedWarningContentKey]);

            var accepted = new MemoryStore();
            accepted.Write(AppFlow.AcceptedWarningKey, "1.0.0");
            accepted.Write(AppFlow.AcceptedWarningContentKey, "1");
            var again = new AppFlow(accepted, "1.0.0");
            again.Start(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Warning, again.Stage, "accepté sous une autre empreinte : relu");
        }

        [Test]
        public void A_new_warning_content_is_shown_again_without_an_application_update()
        {
            var store = new MemoryStore();
            AcceptedBefore(store, "1.0.0");
            var unchanged = new AppFlow(store, "1.0.0");
            Assert.IsTrue(unchanged.WarningAccepted);

            var rewritten = new AppFlow(store, "1.0.0", "texte-2");
            Assert.IsFalse(rewritten.WarningAccepted);
            rewritten.Start(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Warning, rewritten.Stage, "contenu changé : relu avant de jouer");
            rewritten.AcceptWarning(cameraAlreadyGranted: true);
            Assert.AreEqual("texte-2", store.Values[AppFlow.AcceptedWarningContentKey]);
            Assert.AreEqual(AppStage.Playing, rewritten.Stage);

            var onlyAppKey = new MemoryStore();
            onlyAppKey.Write(AppFlow.AcceptedWarningKey, "1.0.0");
            var older = new AppFlow(onlyAppKey, "1.0.0");
            older.Start(cameraAlreadyGranted: true);
            Assert.AreEqual(AppStage.Warning, older.Stage, "acceptation sans version de contenu : relu une fois");
        }

        [Test]
        public void Transitions_out_of_order_are_refused()
        {
            var flow = new AppFlow(new MemoryStore(), "1");
            Assert.Throws<InvalidOperationException>(() => flow.AcceptWarning(false));
            Assert.Throws<InvalidOperationException>(() => flow.ConfirmCameraExplanation());
            flow.Start(false);
            Assert.Throws<InvalidOperationException>(() => flow.Start(false));
            Assert.Throws<ArgumentException>(() => new AppFlow(new MemoryStore(), string.Empty));
        }

        internal sealed class MemoryStore : IKeyValueStore
        {
            public Dictionary<string, string> Values { get; } = new Dictionary<string, string>();

            public bool TryRead(string key, out string value) => Values.TryGetValue(key, out value);

            public void Write(string key, string value) => Values[key] = value;
        }
    }
}
