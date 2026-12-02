using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.XR.ARFoundation;

namespace Game.App.Tests
{
    /// <summary>Exige les copies de <c>balance/</c> : la CI lance <c>BalanceSync.SyncOrFail</c> avant.</summary>
    public sealed class MainScenePlayModeTests
    {
        [UnityTest]
        public IEnumerator Nothing_AR_starts_before_consent_then_the_AR_camera_is_created()
        {
            PlayerPrefs.DeleteKey(AppFlow.AcceptedWarningKey);
            yield return SceneManager.LoadSceneAsync("Main", LoadSceneMode.Single);
            yield return null;

            var bootstrap = Object.FindFirstObjectByType<AppBootstrap>();
            Assert.IsNotNull(bootstrap, "La scène Main doit contenir AppBootstrap.");
            Assert.IsNotNull(bootstrap.Runtime, "réglages de balance/ absents ? lancer BalanceSync.SyncOrFail");
            Assert.AreEqual(AppStage.Warning, bootstrap.Runtime.Flow.Stage);
            Assert.IsNull(bootstrap.Rig);
            Assert.IsNull(Object.FindFirstObjectByType<ARSession>(), "aucune session AR avant l'avertissement");
            Assert.IsNull(bootstrap.Runtime.Backend, "aucun backend avant l'avertissement");

            bootstrap.Runtime.Flow.AcceptWarning(cameraAlreadyGranted: true);
            yield return null;

            Assert.IsNotNull(bootstrap.Rig);
            Assert.IsNotNull(bootstrap.Rig.Session);
            Assert.AreSame(bootstrap.Rig.Camera, Camera.main);
            Assert.IsNotNull(Camera.main.GetComponent<ARCameraBackground>());
            Assert.IsInstanceOf<M2TestBackend>(bootstrap.Runtime.Backend, "sans NakamaConfig : backend de test M2");
        }
    }
}
