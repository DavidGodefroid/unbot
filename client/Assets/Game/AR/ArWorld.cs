using System;
using System.Threading.Tasks;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.Tracking;
using Game.AR.World;
using Game.Core.Contracts;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Game.AR
{
    /// <summary>
    /// Racine du monde réel vu par le jeu : possède la grille d'occupation et son alimentation
    /// par la profondeur, la liste des plans, la géométrie et la pose du joueur. À chaque
    /// image : pose, publication de la grille, puis, au plus toutes les
    /// <see cref="NavigationInterval"/> secondes et seulement si quelque chose a changé,
    /// reconstruction du sol et de la navigation dans une tâche. Une reconstruction en échec
    /// est abandonnée et relancée après un délai qui double à chaque échec consécutif, jusqu'à
    /// <see cref="MaxRetryDelay"/> secondes, avec un seul journal par cause
    /// (<see cref="RetryBackoff"/>). Après une reconstruction réussie, la suivante peut partir
    /// <see cref="NavigationInterval"/> après le lancement de celle-ci, quel que soit le délai
    /// accumulé par les échecs d'avant.
    /// <para>Tant qu'une reconstruction tourne, la grille d'occupation n'est pas publiée : la
    /// tâche lit son instantané. Les lignes de vue ont alors une ou deux images de retard, le
    /// temps de la reconstruction (1,6 ms mesurés hors Unity sur la rue de test).</para>
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Créé et initialisé par <see cref="ArRig"/>.</para>
    /// </summary>
    public sealed class ArWorld : MonoBehaviour
    {
        AROcclusionManager _occlusion;
        ARCameraManager _camera;
        ARPlaneManager _planeManager;
        PlaneOccluder _occluder;
        OccupancyGridRunner _runner;
        PlaneSource _planes;
        ArWorldGeometry _geometry;
        ArPlayerPose _pose;
        Action _buildBack;
        Task _build;
        RetryBackoff _retry;
        readonly TierTracker _tier = new TierTracker();

        /// <summary>Délai minimal entre deux reconstructions de la navigation, en secondes.</summary>
        public float NavigationInterval { get; set; } = 0.25f;

        /// <summary>Plafond du délai avant de relancer une reconstruction en échec, en secondes.</summary>
        public float MaxRetryDelay { get; set; } = 8f;

        /// <summary>Géométrie du monde réel, repère du jeu. Nulle avant <see cref="Initialize"/>.</summary>
        public IWorldGeometry Geometry => _geometry;

        /// <summary>Pose de la caméra du joueur, repère du jeu. Nulle avant <see cref="Initialize"/>.</summary>
        public IPlayerPose PlayerPose => _pose;

        /// <summary>Passage du repère de la session (celui des objets Unity) au repère du jeu,
        /// pour placer à l'écran ce que la simulation exprime dans le second.</summary>
        public FloorFrame Frame => _geometry?.Frame;

        /// <summary>Niveau d'appareil A, B ou C (<see cref="TierTracker"/>). Faux tant qu'il n'est
        /// pas connu ; C après 5 s sans réponse, comptées depuis le démarrage de la session AR
        /// (<c>ARSession.state</c> à <c>SessionInitializing</c> ou <c>SessionTracking</c>) ; sur
        /// ARCore la réponse peut passer de C à B peu après. Pendant une partie
        /// (<see cref="HoldTier"/>), le niveau ne change plus : une bascule attend le prochain scan.</summary>
        public bool TryGetDeviceTier(out DeviceTier tier)
        {
            tier = _tier.Tier;
            return _tier.IsKnown;
        }

        /// <summary>Vrai pendant une partie, hors scan : le niveau retenu, donc la source de la
        /// grille, ne change plus ; faux pendant le scan, où une bascule (C puis B sur ARCore)
        /// s'applique. Une bascule en pleine partie viderait la grille sous les robots.</summary>
        public bool HoldTier
        {
            get => _tier.Held;
            set => _tier.Held = value;
        }

        /// <summary>Relie le monde aux gestionnaires AR. À appeler une fois, avant la première image.</summary>
        /// <param name="occlusion">Gestionnaire d'occlusion de la caméra AR.</param>
        /// <param name="cameraManager">Gestionnaire de la caméra AR.</param>
        /// <param name="planeManager">Gestionnaire de plans de l'origine XR.</param>
        /// <param name="occupancy">Réglages de la grille ; <c>null</c> pour les valeurs par défaut (annexe E, règle d'intégration de l'ADR 0004).</param>
        /// <param name="world">Réglages du sol et de la navigation ; <c>null</c> pour ceux de l'annexe E.</param>
        /// <param name="pose">Réglages de la pose ; <c>null</c> pour les valeurs par défaut.</param>
        public void Initialize(
            AROcclusionManager occlusion,
            ARCameraManager cameraManager,
            ARPlaneManager planeManager,
            OccupancySettings occupancy = null,
            WorldSettings world = null,
            PoseSettings pose = null)
        {
            if (_runner != null)
            {
                throw new InvalidOperationException("ArWorld est déjà initialisé.");
            }

            _occlusion = occlusion;
            _camera = cameraManager;
            _planeManager = planeManager;
            _runner = new OccupancyGridRunner(occlusion, cameraManager, occupancy);
            // Mêmes règles et réglages que la grille du niveau C (OccupancyGridRunner).
            _occluder = PlaneOccluder.Create(new PlaneVoxelizer(occupancy));
            _planes = new PlaneSource(planeManager);
            _geometry = new ArWorldGeometry(_runner.Snapshot, world);
            _pose = new ArPlayerPose(cameraManager, _geometry.Frame, pose);
            _buildBack = BuildBack;
            _retry = new RetryBackoff(NavigationInterval, Mathf.Max(NavigationInterval, MaxRetryDelay));
        }

        void Update()
        {
            ArMarkers.World.Begin();
            try
            {
                Step();
            }
            finally
            {
                ArMarkers.World.End();
            }
        }

        /// <summary>Tâche de reconstruction, marquée pour le profileur.</summary>
        void BuildBack()
        {
            ArMarkers.Navigation.Begin();
            try
            {
                _geometry.BuildBack();
            }
            finally
            {
                ArMarkers.Navigation.End();
            }
        }

        void Step()
        {
            if (_runner == null)
            {
                return;
            }

            _pose.Tick(Time.unscaledTimeAsDouble);
            _geometry.SetPlayer(_pose.SessionPosition);
            bool classified = DeviceTierDetector.TryDetect(_occlusion, out DeviceTier detected);
            ARSessionState session = ARSession.state;
            bool running = session == ARSessionState.SessionInitializing || session == ARSessionState.SessionTracking;
            if (_tier.Update(classified, detected, Time.unscaledTime, running))
            {
                OnTierChanged();
            }

            if (_build != null)
            {
                if (!_build.IsCompleted)
                {
                    return;
                }

                if (_build.IsFaulted)
                {
                    _geometry.CancelBuild();
                    if (_retry.Failed(_build.Exception, Time.unscaledTime))
                    {
                        Debug.LogException(_build.Exception);
                    }
                }
                else
                {
                    _geometry.Swap();
                    _retry.Succeeded();
                }

                _build = null;
            }

            _runner.Tick(_planes, _pose.SessionPosition);
            _occluder.Apply(_tier.UsesPlanes, _planes, _pose.SessionPosition);
            if (_retry.IsDue(Time.unscaledTime) && _geometry.IsStale(_planes.Version))
            {
                _retry.Started(Time.unscaledTime);
                _geometry.PrepareBuild(_planes.Planes, _planes.Version);
                _build = Task.Run(_buildBack);
            }
        }

        /// <summary>Niveau C : la grille vient des plans, et leurs volumes masquent les robots au
        /// rendu (<see cref="PlaneOccluder"/>, annexe E). Le fond caméra est alors demandé avant les
        /// objets opaques (<c>CameraBackgroundRenderingMode.BeforeOpaques</c>, AR Foundation 6.3.5) :
        /// dessiné après eux, il ne remplirait pas les pixels où l'occlusion a écrit sa profondeur.
        /// Sur iOS, la segmentation des personnes masque les robots derrière les passants (annexe E) ;
        /// demandée seulement là, où il n'y a pas de profondeur d'environnement à préférer. NON
        /// VÉRIFIÉ : que <c>ARCameraBackground</c> applique cette occlusion sans profondeur
        /// d'environnement.</summary>
        void OnTierChanged()
        {
            bool planes = _tier.UsesPlanes;
            _runner.UsePlanes = planes;
            if (_planeManager != null)
            {
                // Murs détectés seulement au niveau C, le seul qui les utilise.
                _planeManager.requestedDetectionMode = planes
                    ? PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical
                    : PlaneDetectionMode.Horizontal;
            }

            if (_camera != null)
            {
                _camera.requestedBackgroundRenderingMode = planes ? CameraBackgroundRenderingMode.BeforeOpaques : CameraBackgroundRenderingMode.Any;
            }
            if (_occlusion != null)
            {
                _occlusion.requestedHumanStencilMode = planes ? HumanSegmentationStencilMode.Fastest : HumanSegmentationStencilMode.Disabled;
                _occlusion.requestedHumanDepthMode = planes ? HumanSegmentationDepthMode.Fastest : HumanSegmentationDepthMode.Disabled;
                _occlusion.requestedOcclusionPreferenceMode = planes ? OcclusionPreferenceMode.PreferHumanOcclusion : OcclusionPreferenceMode.PreferEnvironmentOcclusion;
            }
        }

        void OnDestroy()
        {
            try
            {
                _build?.Wait();
            }
            catch (AggregateException exception)
            {
                Debug.LogException(exception);
            }

            _build = null;
            _runner?.Dispose();
            if (_occluder != null)
            {
                Destroy(_occluder.gameObject);
            }

            _planes?.Dispose();
            _pose?.Dispose();
            _runner = null;
        }
    }
}
