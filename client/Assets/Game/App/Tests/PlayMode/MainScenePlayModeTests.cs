using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.XR.ARFoundation;

namespace Game.App.Tests
{
    public sealed class MainScenePlayModeTests
    {
        [UnityTest]
        public IEnumerator MainSceneCreatesTheArCamera()
        {
            yield return SceneManager.LoadSceneAsync("Main", LoadSceneMode.Single);
            yield return null;

            var bootstrap = Object.FindFirstObjectByType<AppBootstrap>();
            Assert.IsNotNull(bootstrap, "La scène Main doit contenir AppBootstrap.");
            Assert.IsNotNull(bootstrap.Rig);
            Assert.IsNotNull(Object.FindFirstObjectByType<ARSession>());
            Assert.AreSame(bootstrap.Rig.Camera, Camera.main);
            Assert.IsNotNull(Camera.main.GetComponent<ARCameraBackground>());
        }
    }
}
