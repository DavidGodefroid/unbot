using System;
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
    /// Point de composition de la scène Main (boucle M2) : rig AR, écrans d'avertissement et de
    /// permission (<see cref="AppFlow"/>), réglages de <c>balance/</c>, choix du backend, puis
    /// <see cref="GameSession"/> appelée à chaque image et ses vues. Pas de VContainer : une seule
    /// scène et une poignée d'objets construits ici à la main, un conteneur n'apporterait rien.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class AppBootstrap : MonoBehaviour
    {
        private AppFlow _flow;
        private HudView _hud;
        private WorldViews _views;
        private BalanceConfig _balance;
        private IBackend _backend;
        private GameSession _session;
        private TextTable _texts;

        public ArRig Rig { get; private set; }

        /// <summary>Monde AR lu par la session. Tant que la pile #11 (<c>ArWorld</c>) n'est pas
        /// fusionnée, rien ne le fournit : l'application reste sur l'écran de scan.</summary>
        public IArWorldSource World { get; set; }

        void Awake()
        {
            Rig = ArRig.Create();
            _texts = new TextTable(Application.systemLanguage == SystemLanguage.French ? Language.French : Language.English);
            var panel = Resources.Load<PanelSettings>("HudPanelSettings") ?? ScriptableObject.CreateInstance<PanelSettings>();
            _hud = HudView.Create(panel, _texts);
            _views = new GameObject("World Views").AddComponent<WorldViews>();
            _balance = BalanceResources.Load();
            _backend = CreateBackend();

            _flow = new AppFlow(new PlayerPrefsAppStore(), Application.version);
            _flow.StageChanged += OnStage;
            _hud.AcceptWarning += () => _flow.AcceptWarning(CameraPermission.IsGranted());
            _hud.ContinueCamera += () =>
            {
                _flow.ConfirmCameraExplanation();
                CameraPermission.Request(this, _flow.OnCameraPermission);
            };
            _hud.OpenSettings += CameraPermission.OpenSettings;
            _hud.PauseToggled += () =>
            {
                if (_session != null)
                {
                    _session.UserPaused = !_session.UserPaused;
                }
            };
            _flow.Start(CameraPermission.IsGranted());
            OnStage(_flow.Stage);
        }

        void Update()
        {
            if (_flow.Stage != AppStage.Playing)
            {
                return;
            }

            if (_session == null)
            {
                if (World == null || !World.IsReady)
                {
                    return;
                }

                // Rien avant le consentement : AppFlow ne donne un Consent qu'à l'étape Playing.
                _session = new GameSession(_flow.Consent, _balance, World, _backend, (ulong)DateTime.UtcNow.Ticks);
                _session.AddListener(new SilentFeedback());
            }

            Camera camera = Rig.Camera;
            var frustum = new ViewFrustum(camera.fieldOfView, camera.aspect);
            _session.Tick(Time.unscaledDeltaTime, _hud.Input.Read(), frustum);
            _hud.Apply(_session.Hud, _session.Threats);
            _views.Apply(_session.Robots.Robots, _session.Pickups, _session.Alpha, World.ToScene);
        }

        void OnApplicationFocus(bool focused)
        {
            if (focused && _flow != null)
            {
                _flow.OnResumedFromSettings(CameraPermission.IsGranted());
            }
        }

        void OnDestroy()
        {
            if (_flow != null)
            {
                _flow.StageChanged -= OnStage;
            }

            (_backend as IDisposable)?.Dispose();
            if (_hud != null)
            {
                Destroy(_hud.gameObject);
            }

            if (_views != null)
            {
                Destroy(_views.gameObject);
            }
        }

        private void OnStage(AppStage stage)
        {
            _hud.ShowStage(stage == AppStage.Warning, stage == AppStage.Permissions, stage == AppStage.CameraDenied);
        }

        /// <summary><c>RpcBackend</c> si un asset <c>NakamaConfig</c> est dans <c>Resources</c>, sinon
        /// <c>OfflineBackend</c> (« score non enregistré »). Pas de cellule en M2 : la localisation
        /// arrive avec M4 (<c>CellIndexers.Create</c>), la menace par défaut s'applique.</summary>
        private static IBackend CreateBackend()
        {
            NakamaConfig config = Resources.Load<NakamaConfig>("NakamaConfig");
            if (config == null)
            {
                return new OfflineBackend();
            }

            IBackend backend = new RpcBackend(NakamaRpcTransport.Create(config.ToEndpoint(), new PlayerPrefsStore()));
            _ = backend.GetProfileAsync(default);
            return backend;
        }
    }
}
