using System;
using System.Threading;
using Game.AR;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Net;
using Game.Presentation;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.App
{
    /// <summary>
    /// Point de composition de la scène Main (boucle M2). À l'éveil : HUD, écrans d'avertissement
    /// et de permission, lecture des réglages de <c>balance/</c> embarqués, et rien d'autre.
    /// <see cref="AppRuntime"/> ne crée le rig AR (donc la session AR, qui sur Android demanderait
    /// la caméra elle-même) et le backend (donc tout appel réseau) qu'une fois le
    /// <see cref="Consent"/> produit par <see cref="AppFlow"/>. Pas de VContainer : une seule
    /// scène et une poignée d'objets construits ici à la main.
    /// Backend : <see cref="M2TestBackend"/> (un Soldat par groupe, aucun réseau) par défaut ;
    /// <c>RpcBackend</c> si un asset <c>NakamaConfig</c> est dans <c>Resources</c>, sauf avec le
    /// symbole <c>UNBOT_M2_TEST</c>, qui force le mode test M2.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class AppBootstrap : MonoBehaviour
    {
#if UNBOT_M2_TEST
        private const bool ForceM2Test = true;
#else
        private const bool ForceM2Test = false;
#endif

        private HudView _hud;
        private WorldViews _views;
        private BalanceConfig _balance;
        private AppRuntime _runtime;
        private Func<System.Numerics.Vector3, System.Numerics.Vector3> _toScene;
        private int _cameraAnswer;

        /// <summary>Rig AR ; nul avant le consentement.</summary>
        public ArRig Rig { get; private set; }

        /// <summary>État de l'application (lu par les tests PlayMode).</summary>
        public AppRuntime Runtime => _runtime;

        void Awake()
        {
            var texts = new TextTable(Application.systemLanguage == SystemLanguage.French ? Language.French : Language.English);
            var panel = Resources.Load<PanelSettings>("HudPanelSettings") ?? ScriptableObject.CreateInstance<PanelSettings>();
            _hud = HudView.Create(panel, texts);
            _views = new GameObject("World Views").AddComponent<WorldViews>();
            try
            {
                _balance = BalanceResources.Load();
            }
            catch (InvalidOperationException exception)
            {
                // Build sans réglages : rien ne peut tourner. Un seul message, puis plus d'Update.
                Debug.LogError(exception.Message);
                enabled = false;
                return;
            }

            var flow = new AppFlow(new PlayerPrefsAppStore(), Application.version);
            flow.StageChanged += OnStage;
            _runtime = new AppRuntime(flow, StartWorld, StartBackend, StartSession);
            _hud.AcceptWarning += () => flow.AcceptWarning(CameraPermission.IsGranted());
            _hud.ContinueCamera += () =>
            {
                flow.ConfirmCameraExplanation();
                CameraPermission.Request(answer => Interlocked.Exchange(ref _cameraAnswer, (int)answer));
            };
            _hud.OpenSettings += CameraPermission.OpenSettings;
            _hud.PauseToggled += () => _runtime.Session?.TogglePause();
            _hud.ResumeRequested += () => _runtime.Session?.Resume();
            flow.Start(CameraPermission.IsGranted());
            OnStage(flow.Stage);
        }

        void Update()
        {
            ApplyCameraAnswer();
            GameSession session = _runtime.Update();
            if (session == null)
            {
                if (_runtime.WaitingForWorld)
                {
                    _hud.ShowWaitingForWorld();
                }

                return;
            }

            Camera camera = Rig.Camera;
            var frustum = new ViewFrustum(camera.fieldOfView, camera.aspect);
            session.Tick(Time.unscaledDeltaTime, _hud.Input.Read(), frustum);
            _hud.Apply(session.Hud, session.Threats);
            _views.Apply(session.Robots.Robots, session.Pickups, session.Alpha, _toScene);
        }

        void OnApplicationFocus(bool focused)
        {
            if (focused && _runtime != null)
            {
                _runtime.Flow.OnResumedFromSettings(CameraPermission.IsGranted());
            }
        }

        void OnDestroy()
        {
            if (_runtime != null)
            {
                _runtime.Flow.StageChanged -= OnStage;
                (_runtime.Backend as IDisposable)?.Dispose();
            }

            if (_hud != null)
            {
                Destroy(_hud.gameObject);
            }

            if (_views != null)
            {
                Destroy(_views.gameObject);
            }
        }

        /// <summary>Réponse déposée par le rappel de la demande système, appliquée ici, sur le fil principal.</summary>
        private void ApplyCameraAnswer()
        {
            var answer = (CameraAnswer)Interlocked.Exchange(ref _cameraAnswer, (int)CameraAnswer.None);
            if (answer == CameraAnswer.Dismissed)
            {
                _runtime.Flow.OnCameraRequestDismissed();
            }
            else if (answer != CameraAnswer.None)
            {
                _runtime.Flow.OnCameraPermission(answer == CameraAnswer.Granted);
            }
        }

        private void OnStage(AppStage stage)
        {
            _hud.ShowStage(stage == AppStage.Warning, stage == AppStage.Permissions, stage == AppStage.CameraDenied);
        }

        /// <summary>Après le consentement seulement : le rig AR, et la session AR avec lui.</summary>
        private IArWorldSource StartWorld()
        {
            Rig = ArRig.Create();
            var world = new ArWorldSource(Rig.World);
            _toScene = world.ToScene;
            return world;
        }

        /// <summary>Après le consentement seulement. Pas de cellule en M2 : la localisation arrive
        /// avec M4 (<c>CellIndexers.Create</c>), la menace par défaut s'applique.</summary>
        private IBackend StartBackend()
        {
            NakamaConfig config = Resources.Load<NakamaConfig>("NakamaConfig");
            if (AppRuntime.ChooseBackend(config != null, ForceM2Test) == BackendChoice.M2Test)
            {
                return new M2TestBackend(_balance.Spawn.ThreatDefaultWithoutLocation, (ulong)DateTime.UtcNow.Ticks);
            }

            IBackend backend = new RpcBackend(NakamaRpcTransport.Create(config.ToEndpoint(), new PlayerPrefsStore()));
            _ = backend.GetProfileAsync(default);
            return backend;
        }

        private GameSession StartSession(Consent consent, IArWorldSource world, IBackend backend)
        {
            var session = new GameSession(consent, _balance, world, backend, (ulong)DateTime.UtcNow.Ticks);
            session.AddListener(new SilentFeedback());
            return session;
        }
    }
}
