using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;

namespace Game.AR
{
    /// <summary>
    /// Les objets AR de la scène : session, origine XR et caméra qui affiche l'image du téléphone.
    /// </summary>
    public sealed class ArRig
    {
        ArRig(ARSession session, XROrigin origin, Camera camera)
        {
            Session = session;
            Origin = origin;
            Camera = camera;
        }

        public ARSession Session { get; }

        public XROrigin Origin { get; }

        public Camera Camera { get; }

        /// <summary>
        /// Crée la même hiérarchie que les menus « XR > AR Session » et « XR > XR Origin (Mobile AR) »
        /// d'AR Foundation 6.3.5 (Editor/ARFoundation/SceneUtils.cs et XROriginCreateUtil.cs).
        /// Les objets sont créés inactifs puis activés une fois reliés, parce que XROrigin.Awake
        /// lit ses champs Camera et CameraFloorOffsetObject.
        /// </summary>
        public static ArRig Create()
        {
            var sessionGo = new GameObject("AR Session");
            sessionGo.SetActive(false);
            var session = sessionGo.AddComponent<ARSession>();
            sessionGo.AddComponent<ARInputManager>();

            var originGo = new GameObject("XR Origin");
            originGo.SetActive(false);
            var offsetGo = new GameObject("Camera Offset");
            offsetGo.transform.SetParent(originGo.transform, false);
            var camera = CreateCamera(offsetGo.transform);

            var origin = originGo.AddComponent<XROrigin>();
            origin.Origin = originGo;
            origin.CameraFloorOffsetObject = offsetGo;
            origin.Camera = camera;
            // Sans cela, XROrigin remonte la caméra de sa hauteur « assise » par défaut (1,1176 m)
            // en mode de suivi Device. Le repère du jeu (y = 0 au sol détecté) sera posé par Game.AR.
            origin.CameraYOffset = 0f;

            originGo.SetActive(true);
            sessionGo.SetActive(true);
            return new ArRig(session, origin, camera);
        }

        static Camera CreateCamera(Transform parent)
        {
            var cameraGo = new GameObject("Main Camera") { tag = "MainCamera" };
            cameraGo.transform.SetParent(parent, false);

            var camera = cameraGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100f;
            cameraGo.AddComponent<AudioListener>();
            cameraGo.AddComponent<ARCameraManager>();
            cameraGo.AddComponent<ARCameraBackground>();

            var position = new InputAction("Position", binding: "<XRHMD>/centerEyePosition", expectedControlType: "Vector3");
            position.AddBinding("<HandheldARInputDevice>/devicePosition");
            var rotation = new InputAction("Rotation", binding: "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion");
            rotation.AddBinding("<HandheldARInputDevice>/deviceRotation");
            var driver = cameraGo.AddComponent<TrackedPoseDriver>();
            driver.positionInput = new InputActionProperty(position);
            driver.rotationInput = new InputActionProperty(rotation);
            return camera;
        }
    }
}
