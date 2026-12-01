using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.XR.ARFoundation;

namespace Game.AR.Tests
{
    public sealed class ArRigPlayModeTests
    {
        // ARSession se désactive seul quand aucun fournisseur AR n'est prêt : le test n'affirme
        // que ce que ArRig.Create() garantit, pas l'état de la session.
        [UnityTest]
        public IEnumerator RigKeepsItsObjectsAndHierarchyAfterAFrame()
        {
            var rig = ArRig.Create();
            yield return null;

            Assert.IsTrue(rig.Session.gameObject.activeSelf);
            Assert.IsNotNull(rig.Session.GetComponent<ARInputManager>());
            Assert.IsTrue(rig.Origin.gameObject.activeInHierarchy);
            Assert.AreSame(rig.Camera, rig.Origin.Camera);
            Assert.AreSame(rig.Origin.CameraFloorOffsetObject.transform, rig.Camera.transform.parent);
            Assert.AreSame(rig.Origin.transform, rig.Camera.transform.parent.parent);
            Assert.AreEqual(0f, rig.Origin.CameraYOffset);
            Assert.IsNotNull(rig.Camera.GetComponent<ARCameraManager>());
            Assert.IsNotNull(rig.Camera.GetComponent<ARCameraBackground>());

            Object.Destroy(rig.Session.gameObject);
            Object.Destroy(rig.Origin.gameObject);
        }
    }
}
