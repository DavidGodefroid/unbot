using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;

namespace Game.AR.Tests
{
    public sealed class ArRigEditModeTests
    {
        ArRig _rig;

        [SetUp]
        public void CreateRig()
        {
            _rig = ArRig.Create();
        }

        [TearDown]
        public void DestroyRig()
        {
            Object.DestroyImmediate(_rig.Session.gameObject);
            Object.DestroyImmediate(_rig.Origin.gameObject);
        }

        [Test]
        public void SessionHasInputManager()
        {
            Assert.IsNotNull(_rig.Session.GetComponent<ARInputManager>());
        }

        [Test]
        public void CameraIsWiredUnderTheOrigin()
        {
            Assert.AreSame(_rig.Camera, _rig.Origin.Camera);
            Assert.AreSame(_rig.Origin.gameObject, _rig.Origin.Origin);
            Assert.AreSame(_rig.Camera.transform.parent.gameObject, _rig.Origin.CameraFloorOffsetObject);
            Assert.AreSame(_rig.Origin.transform, _rig.Camera.transform.parent.parent);
            Assert.AreEqual(0f, _rig.Origin.CameraYOffset);
        }

        [Test]
        public void CameraShowsTheArBackgroundAndFollowsTheDevice()
        {
            var go = _rig.Camera.gameObject;
            Assert.AreEqual("MainCamera", go.tag);
            Assert.IsNotNull(go.GetComponent<ARCameraManager>());
            Assert.IsNotNull(go.GetComponent<ARCameraBackground>());
            Assert.AreSame(go.GetComponent<ARCameraManager>(), _rig.CameraManager);
            Assert.IsNotNull(_rig.Occlusion);
            Assert.AreSame(go.GetComponent<AROcclusionManager>(), _rig.Occlusion);
            var driver = go.GetComponent<TrackedPoseDriver>();
            Assert.IsNotNull(driver);
            Assert.AreEqual(1, driver.positionInput.action.bindings.Count);
            Assert.AreEqual(1, driver.rotationInput.action.bindings.Count);
        }
    }
}
