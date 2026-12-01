using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.AR.Tests
{
    public sealed class ArRigPlayModeTests
    {
        [UnityTest]
        public IEnumerator RigSurvivesAFrameAndCreatesTheTrackablesParent()
        {
            var rig = ArRig.Create();
            yield return null;

            Assert.IsTrue(rig.Session.isActiveAndEnabled);
            Assert.IsTrue(rig.Origin.isActiveAndEnabled);
            Assert.IsNotNull(rig.Origin.TrackablesParent);
            Assert.AreSame(rig.Camera, Camera.main);

            Object.Destroy(rig.Session.gameObject);
            Object.Destroy(rig.Origin.gameObject);
        }
    }
}
