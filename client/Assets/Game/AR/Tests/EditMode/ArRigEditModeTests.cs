using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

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

        [Test]
        public void OriginDetectsHorizontalPlanesUntilTierCAddsVerticalOnes()
        {
            var planes = _rig.Origin.GetComponent<ARPlaneManager>();
            Assert.IsNotNull(planes);
            Assert.AreSame(planes, _rig.PlaneManager);
            // Verticaux : murs du niveau C seulement (annexe E), ajoutés par ArWorld quand ce niveau
            // est retenu ; le niveau n'est pas connu à la création. Jamais les plans quelconques.
            Assert.AreEqual(PlaneDetectionMode.Horizontal, planes.requestedDetectionMode);
            Assert.IsNull(planes.planePrefab, "aucun plan n'est affiché");
        }

        [Test]
        public void OriginCarriesADisabledImageManagerForTheColocalizationCode()
        {
            // Créé par ArRig, plus par Game.App : désactivé et sans bibliothèque, pour que
            // QrImageTracker y pose sa bibliothèque mutable avant de l'activer.
            var images = _rig.Origin.GetComponent<ARTrackedImageManager>();
            Assert.IsNotNull(images);
            Assert.AreSame(images, _rig.TrackedImages);
            Assert.AreEqual(1, _rig.Origin.GetComponents<ARTrackedImageManager>().Length);
            Assert.IsFalse(images.enabled, "activé sans bibliothèque, il se désactiverait au démarrage");
            Assert.IsNull(images.referenceLibrary, "pas de bibliothèque sérialisée");
            Assert.IsNull(images.trackedImagePrefab, "aucun objet affiché sur le code");
            Assert.AreEqual(1, images.requestedMaxNumberOfMovingImages);
        }

        [Test]
        public void CameraAsksForEnvironmentDepthOcclusionAndAmbientLight()
        {
            // Occlusion du rendu sur téléphone : AROcclusionManager et ARCameraBackground sur la
            // caméra, sans ARShaderOcclusion (réservé aux casques, il couperait cette occlusion).
            var go = _rig.Camera.gameObject;
            Assert.AreEqual(EnvironmentDepthMode.Fastest, _rig.Occlusion.requestedEnvironmentDepthMode);
            Assert.AreEqual(OcclusionPreferenceMode.PreferEnvironmentOcclusion, _rig.Occlusion.requestedOcclusionPreferenceMode);
            Assert.IsNull(go.GetComponent<ARShaderOcclusion>());
            Assert.AreEqual(LightEstimation.AmbientIntensity, _rig.CameraManager.requestedLightEstimation);
        }

        [Test]
        public void WorldExposesGeometryAndPlayerPoseForTheSimulation()
        {
            ArWorld world = _rig.World;
            Assert.IsNotNull(world);
            Assert.AreSame(_rig.Origin.gameObject, world.gameObject);
            Assert.IsNotNull(world.Geometry);
            Assert.IsNotNull(world.PlayerPose);
            Assert.IsNotNull(world.Frame);
            Assert.IsFalse(world.Frame.HasFloor, "aucun sol avant la première image");
            Assert.AreEqual(0.2f, world.Geometry.NavCellSize);
            Assert.AreEqual(0f, world.Geometry.PlayableArea);
            Assert.IsTrue(world.PlayerPose.IsLightSufficient, "sans estimation, la lumière est tenue pour suffisante");
            Assert.Throws<System.InvalidOperationException>(() => world.Initialize(_rig.Occlusion, _rig.CameraManager, _rig.PlaneManager));
        }
    }
}
