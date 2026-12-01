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
            CameraManager = camera.GetComponent<ARCameraManager>();
            Occlusion = camera.GetComponent<AROcclusionManager>();
        }

        public ARSession Session { get; }

        public XROrigin Origin { get; }

        public Camera Camera { get; }

        /// <summary>Paramètres et images de la caméra de l'appareil.</summary>
        public ARCameraManager CameraManager { get; }

        /// <summary>Profondeur d'environnement : occlusion au rendu et grille d'occupation.</summary>
        public AROcclusionManager Occlusion { get; }

        /// <summary>
        /// Crée la hiérarchie décrite par la documentation d'AR Foundation (scene-setup.md) :
        /// « AR Session », et « XR Origin » > « Camera Offset » > « Main Camera ».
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

            // Noir uni tant que la première image du téléphone n'est pas arrivée : pas de skybox
            // derrière le monde réel.
            var camera = cameraGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            // AR Foundation calcule la projection avec les plans de la caméra : le plan proche par
            // défaut (0,3 m) couperait un objet virtuel tenu à bout de bras.
            camera.nearClipPlane = 0.1f;

            // ARCameraManager reçoit les images et la projection de l'appareil ; ARCameraBackground
            // les dessine derrière la scène (il exige un ARCameraManager sur le même objet).
            cameraGo.AddComponent<ARCameraManager>();
            cameraGo.AddComponent<ARCameraBackground>();

            // AROcclusionManager demande la profondeur d'environnement (mode « Fastest » par
            // défaut dans les sources 6.3.5). Sans prise en charge par l'appareil, il ne fait rien.
            cameraGo.AddComponent<AROcclusionManager>();

            // La pose vient du périphérique HandheldARInputDevice d'AR Foundation, seul périphérique
            // de pose d'un téléphone. Les actions définies ici, sans asset, sont activées et
            // désactivées par le TrackedPoseDriver lui-même.
            var driver = cameraGo.AddComponent<TrackedPoseDriver>();
            driver.positionInput = HandheldControl("devicePosition");
            driver.rotationInput = HandheldControl("deviceRotation");
            return camera;
        }

        static InputActionProperty HandheldControl(string control)
        {
            return new InputActionProperty(new InputAction(binding: "<HandheldARInputDevice>/" + control));
        }
    }
}
