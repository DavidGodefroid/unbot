using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Game.AR
{
    /// <summary>
    /// Les objets AR de la scène : session, origine XR et caméra qui affiche l'image du téléphone,
    /// avec la détection des plans horizontaux, le suivi du QR code de colocalisation, l'occlusion
    /// du rendu et le monde vu par le jeu.
    /// <para>Occlusion du rendu, lue dans la documentation 6.3.5 (« Configure occlusion in your
    /// project ») : sur téléphone, <c>AROcclusionManager</c> et <c>ARCameraBackground</c> sur la
    /// caméra suffisent, le second écrivant la profondeur de l'environnement avec l'image.
    /// <c>ARShaderOcclusion</c> est réservé aux casques et désactiverait cette occlusion : il
    /// n'est pas ajouté. Avec URP, c'est <c>ARBackgroundRendererFeature</c> (posée par
    /// <c>ProjectSetup</c>) qui dessine ce fond. NON COMPILÉ, non observé sur appareil.</para>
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
            PlaneManager = origin.GetComponent<ARPlaneManager>();
            TrackedImages = origin.GetComponent<ARTrackedImageManager>();
            World = origin.GetComponent<ArWorld>();
        }

        public ARSession Session { get; }

        public XROrigin Origin { get; }

        public Camera Camera { get; }

        /// <summary>Paramètres et images de la caméra de l'appareil.</summary>
        public ARCameraManager CameraManager { get; }

        /// <summary>Profondeur d'environnement : occlusion au rendu et grille d'occupation.</summary>
        public AROcclusionManager Occlusion { get; }

        /// <summary>Plans horizontaux détectés : sol du jeu et emprise de la navigation.</summary>
        public ARPlaneManager PlaneManager { get; }

        /// <summary>
        /// Suivi du QR code de l'hôte (colocalisation, section 5, étape 4), désactivé et sans
        /// bibliothèque : <see cref="QrImageTracker"/> lui donne une bibliothèque mutable créée à
        /// l'exécution, y ajoute le code, puis l'active.
        /// </summary>
        public ARTrackedImageManager TrackedImages { get; }

        /// <summary>Géométrie du monde réel et pose du joueur, pour la simulation.</summary>
        public ArWorld World { get; }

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

            // Plans horizontaux (sol, tables) ; les verticaux (murs) ne servent qu'au niveau C
            // (annexe E) : ArWorld les ajoute quand ce niveau est retenu (PlaneDetectionMode est un
            // [Flags] en 6.3.5), pour ne pas payer leur détection aux niveaux A et B. ARPlaneManager
            // exige un XROrigin sur le même objet et, sans prefab, crée pour chaque plan un objet vide
            // portant un ARPlane.
            var planes = originGo.AddComponent<ARPlaneManager>();
            planes.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            // Suivi d'images pour la colocalisation. Lu dans les sources 6.3.5 : activé sans
            // bibliothèque, ARTrackedImageManager se désactive au démarrage (OnBeforeStart) ; il est
            // donc créé désactivé, sans bibliothèque sérialisée ni prefab. CreateRuntimeLibrary()
            // crée le sous-système au besoin (EnsureSubsystemInstanceSet) : QrImageTracker peut
            // créer la bibliothèque mutable sur un gestionnaire désactivé. Un seul code suivi.
            var images = originGo.AddComponent<ARTrackedImageManager>();
            images.enabled = false;
            images.requestedMaxNumberOfMovingImages = 1;

            var world = originGo.AddComponent<ArWorld>();
            world.Initialize(camera.GetComponent<AROcclusionManager>(), camera.GetComponent<ARCameraManager>(), planes);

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
            // L'estimation de la luminosité ambiante sert à la pause « trop sombre » ; aucune
            // image n'est lue pour cela.
            var cameraManager = cameraGo.AddComponent<ARCameraManager>();
            cameraManager.requestedLightEstimation = LightEstimation.AmbientIntensity;
            cameraGo.AddComponent<ARCameraBackground>();

            // AROcclusionManager demande la profondeur d'environnement : elle masque les robots
            // derrière le décor et nourrit la grille d'occupation. Les deux valeurs ci-dessous sont
            // celles par défaut des sources 6.3.5, écrites pour ne pas en dépendre : ARCore n'a que
            // « Fastest », et l'environnement passe avant la segmentation des personnes (niveau C,
            // iOS : à revoir au lot M3). Sans prise en charge par l'appareil, il ne fait rien.
            var occlusion = cameraGo.AddComponent<AROcclusionManager>();
            occlusion.requestedEnvironmentDepthMode = EnvironmentDepthMode.Fastest;
            occlusion.requestedOcclusionPreferenceMode = OcclusionPreferenceMode.PreferEnvironmentOcclusion;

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
