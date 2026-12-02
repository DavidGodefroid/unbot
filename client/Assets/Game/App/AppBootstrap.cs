using System;
using System.Threading;
using Game.AR;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Net;
using Game.Presentation;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Game.App
{
    /// <summary>
    /// Point de composition de la scène Main. À l'éveil : réglages du joueur, HUD et écrans,
    /// lecture des réglages de <c>balance/</c> embarqués, et rien d'autre. <see cref="AppRuntime"/>
    /// ne crée le rig AR (donc la session AR, qui sur Android demanderait la caméra elle-même) et le
    /// backend (donc tout appel réseau) qu'une fois le <see cref="Consent"/> produit par
    /// <see cref="AppFlow"/> ; avec un serveur, l'écran Démarrage (<see cref="ConnectionScreen"/>)
    /// attend alors sa réponse. Les écrans de menu s'ouvrent en pause ; Réglages, Compte et
    /// Confidentialité aussi sans session, dès l'avertissement (<see cref="AppScreens"/>, ADR 0009).
    /// Pas de VContainer : une seule scène et une poignée d'objets construits ici à la main.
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

        private readonly PresentationSettings _presentation = new PresentationSettings();
        private PlayerPrefsAppStore _store;
        private PlayerSettings _player;
        private PanelSettings _panel;
        private HudView _hud;
        private MenuView _menu;
        private WorldViews _views;
        private SynthFeedbackOutput _sounds;
        private BalanceConfig _balance;
        private AppRuntime _runtime;
        private AppScreens _screens;
        private MenuModels _models;
        private NakamaConfig _nakama;
        private NakamaRpcTransport _transport;
        private Func<System.Numerics.Vector3, System.Numerics.Vector3> _toScene;
        private int _cameraAnswer;
        private TierNotice _tierNotice;
        private SquadRuntime _squad;
        private readonly SquadLinkRouter _router = new SquadLinkRouter(new QrPayloadLinkDecoder());
        private DeepLinkSource _links;
        private bool _offlineLinkNotice;

        /// <summary>Rig AR ; nul avant le consentement.</summary>
        public ArRig Rig { get; private set; }

        /// <summary>État de l'application (lu par les tests PlayMode).</summary>
        public AppRuntime Runtime => _runtime;

        void Awake()
        {
            _store = new PlayerPrefsAppStore();
            _player = PlayerSettings.Parse(_store.TryRead(PlayerSettings.StoreKey, out string saved) ? saved : null);
            _panel = Resources.Load<PanelSettings>("HudPanelSettings") ?? ScriptableObject.CreateInstance<PanelSettings>();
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

            // Sons des robots synthétisés par code ; les clips se préparent pendant le scan.
            _sounds = SynthFeedbackOutput.Create(_balance.Robots, v => _toScene != null ? _toScene(v) : v);

            // Charger l'asset ne contacte rien : le réseau attend le consentement.
            _nakama = Resources.Load<NakamaConfig>("NakamaConfig");
            var flow = new AppFlow(_store, Application.version);
            flow.StageChanged += OnStage;
            _runtime = new AppRuntime(flow, StartWorld, StartBackend, StartSession);
            if (AppRuntime.ChooseBackend(_nakama != null, ForceM2Test) == BackendChoice.Nakama)
            {
                _runtime.UseConnection(new ConnectionScreen(_presentation), () => new OfflineBackend());
            }

            _screens = new AppScreens(_runtime);
            _screens.Navigator.Changed += OnScreen;
            // Escouade : écran ouvert en combat pendant une escouade (ou pour dire qu'aucune n'est possible),
            // menus ouverts par la pause de l'escouade et non par celle du solo figé.
            _screens.SquadInProgress = () => (_squad?.InProgress ?? false) || _offlineLinkNotice;
            _screens.SquadPlaying = () => _squad?.Session != null;
            _screens.SquadPaused = () => _squad?.Safety?.Paused ?? false;

            // Liens profonds écoutés dès l'éveil : un lien reçu avant la session (avertissement, scan) est
            // gardé par le routeur jusqu'au consentement et à l'écran Escouade (ADR 0009).
            _links = new DeepLinkSource(OfferLink);
            var settings = new SettingsScreen(_player, text => _store.Write(PlayerSettings.StoreKey, text));
            settings.LanguageChanged += _ => BuildViews();
            settings.HandChanged += _ => _hud.SetControlsOnLeft(_player.ControlsOnLeft);
            settings.TextScaleChanged += _ => BuildViews();
            // Compte : aucune connexion pour l'afficher ; export et suppression la demandent, après l'avertissement.
            var account = new AccountScreen(new DeferredAccountService(() => flow.WarningAccepted, ConnectAccount));
            // Compte supprimé : tout s'arrête ; un nouveau compte n'est créé qu'au geste du joueur (MenuView.RestartRequested).
            account.Deleted += _runtime.StopAfterDeletion;
            _models = new MenuModels { Profile = new ProfileScreen(_balance), Settings = settings, Account = account };
            BuildViews();
            flow.Start(CameraPermission.IsGranted());
            OnStage(flow.Stage);
        }

        void Update()
        {
            ApplyCameraAnswer();
            GameSession session = _runtime.Update(Time.unscaledDeltaTime);
            _hud.ShowConnection(_runtime.ShowsConnection ? _runtime.Connection : null);
            _screens.Update();
            _menu.Apply(_screens.Current);
            if (session == null)
            {
                if (_runtime.WaitingForWorld && !_runtime.ShowsConnection)
                {
                    _hud.ShowWaitingForWorld();
                }

                // Hors partie (scan, menus) : un clip synthétisé par image, aucun pendant le combat.
                _sounds.PrepareNext();

                return;
            }

            Camera camera = Rig.Camera;
            var frustum = new ViewFrustum(camera.fieldOfView, camera.aspect);
            RawInput raw = _hud.Input.Read();
            if (UpdateSquad(raw, frustum))
            {
                return;
            }

            session.Tick(Time.unscaledDeltaTime, raw, frustum);
            _hud.Apply(session.Hud, session.Threats);
            _hud.ApplyCombat(session.Combat, session.Streak);
            _tierNotice.Update(session.Hud.Screen);
            _hud.ShowTierNotice(_tierNotice.Visible);
            // Animation au temps du jeu : figée en pause (du joueur ou de sécurité).
            _views.Apply(session.Robots.Robots, session.Pickups, session.Alpha, session.AnimationSeconds, _toScene);
        }

        /// <summary>Arrière-plan (appel, verrouillage) : pause du joueur, jamais levée d'elle-même.</summary>
        void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                _runtime?.Session?.Suspend();
                _squad?.Safety?.Suspend();
            }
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
            _squad?.Dispose();
            _links?.Dispose();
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

        /// <summary>HUD et écrans dans la langue des réglages ; refaits quand elle change.</summary>
        private void BuildViews()
        {
            if (_hud != null)
            {
                Destroy(_hud.gameObject);
            }

            var texts = new TextTable(TextTable.Resolve(_player.Language, Application.systemLanguage.ToString()));
            _hud = HudView.Create(_panel, texts, _player.TextScale);
            _hud.SetControlsOnLeft(_player.ControlsOnLeft);
            AppFlow flow = _runtime.Flow;
            _hud.AcceptWarning += () => flow.AcceptWarning(CameraPermission.IsGranted());
            _hud.ContinueCamera += () =>
            {
                flow.ConfirmCameraExplanation();
                CameraPermission.Request(answer => Interlocked.Exchange(ref _cameraAnswer, (int)answer));
            };
            _hud.OpenSettings += CameraPermission.OpenSettings;
            // Pendant une escouade, la pause et la reprise sont celles de l'escouade ; le solo reste figé.
            _hud.PauseToggled += () =>
            {
                if (_squad?.Safety != null)
                {
                    _squad.Safety.TogglePause();
                }
                else
                {
                    _runtime.Session?.TogglePause();
                }
            };
            _hud.ResumeRequested += () =>
            {
                if (_squad?.Safety != null)
                {
                    _squad.Safety.Resume();
                }
                else
                {
                    _runtime.Session?.Resume();
                }
            };
            _hud.MenuRequested += screen => _screens.Open(screen);
            _hud.SettingsRequested += () => _screens.Open(ScreenId.Settings);
            _hud.PlayOffline += () => _runtime.Connection?.ChooseOffline();
            _hud.RetryConnection += () => _ = _runtime.Connection?.RetryAsync(default);
            _hud.UpdateRequested += () =>
            {
                string store = StoreLinks.For(Application.platform == RuntimePlatform.IPhonePlayer);
                if (store.Length > 0)
                {
                    Application.OpenURL(store);
                }
            };
            _menu = new MenuView(_hud.Root, texts, _models, _player.TextScale);
            _menu.BackRequested += _screens.Back;
            _menu.OpenRequested += screen => _screens.Open(screen);
            _menu.RestartRequested += () => SceneManager.LoadScene(0);
            OnStage(flow.Stage);
        }

        /// <summary>
        /// Escouade (issue #22) : liens profonds, écran Escouade, et, pendant une escouade, le jeu
        /// d'escouade à la place du solo, qui reste figé : sécurité, pause, HUD (vie, à terre, relève,
        /// coéquipiers) et robots. Rend vrai si l'escouade a tenu l'image.
        /// </summary>
        private bool UpdateSquad(in RawInput raw, ViewFrustum frustum)
        {
            RouteLinks();
            if (_squad == null)
            {
                return false;
            }

            _squad.Update(Time.unscaledDeltaTime, raw, frustum, _screens.Current == ScreenId.Squad);
            if (_squad.OpenRequested)
            {
                _squad.OpenRequested = false;
                _screens.Open(ScreenId.Squad);
            }

            if (_squad.Session == null)
            {
                _hud.ApplySquadMarkers(Array.Empty<SquadMateMarker>());
                return false;
            }

            _hud.Apply(_squad.Safety.Hud, _squad.Threats);
            _hud.ApplySquadMarkers(_squad.Markers.Markers);
            var none = Array.Empty<Game.Core.Spawning.PickupEvent>();
            _views.Apply(_squad.Robots.Robots, none, _squad.Alpha, _squad.AnimationSeconds, _toScene);
            return true;
        }

        /// <summary>Lien reçu du système, à tout moment : à l'écran Escouade s'il existe, sinon gardé.</summary>
        private void OfferLink(string url)
        {
            if (_squad != null)
            {
                _squad.OpenRequested |= _squad.Target.Offer(_router, url);
            }
            else
            {
                _router.Offer(url);
            }
        }

        /// <summary>À chaque image : un lien gardé part après le consentement ; sans escouade possible
        /// dans cette session (hors connexion, mode test), l'écran Escouade le dit.</summary>
        private void RouteLinks()
        {
            _links.Drain();
            bool available = _runtime.Session == null || _squad != null;
            SquadLinkOutcome outcome = _router.Update(_runtime.Flow.Consent != null, _squad?.Target, available);
            if (outcome == SquadLinkOutcome.Unavailable)
            {
                _offlineLinkNotice = true;
                _screens.Open(ScreenId.Squad);
            }
            else if (_squad != null && _squad.Target.Show(outcome, _router.LastStatus))
            {
                _squad.OpenRequested = true;
            }
        }

        /// <summary>Un écran qui lit le serveur se charge à son ouverture.</summary>
        private void OnScreen(ScreenId screen)
        {
            if (screen != ScreenId.Squad)
            {
                _offlineLinkNotice = false;
            }

            GameSession session = _runtime.Session;
            if (screen == ScreenId.Profile && session != null)
            {
                _ = _models.Profile.LoadAsync(_runtime.Backend, session.Simulation, default);
            }
            else if (screen == ScreenId.Leaderboards && _models.Leaderboards != null)
            {
                _ = _models.Leaderboards.SelectAsync(_models.Leaderboards.Kind, default);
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

        /// <summary>Après le consentement seulement. Pas de cellule : la localisation arrive avec
        /// <c>CellIndexers.Create</c> (autre lot), la menace par défaut s'applique.</summary>
        private IBackend StartBackend()
        {
            if (!UsesServer())
            {
                return new M2TestBackend(_balance.Spawn.ThreatDefaultWithoutLocation, (ulong)DateTime.UtcNow.Ticks);
            }

            // Le profil est demandé par l'écran Démarrage (AppRuntime.UseConnection).
            return new RpcBackend(Transport());
        }

        private bool UsesServer() => _nakama != null && AppRuntime.ChooseBackend(true, ForceM2Test) == BackendChoice.Nakama;

        /// <summary>Un seul transport, créé au premier besoin : la session ou une opération du compte.</summary>
        private NakamaRpcTransport Transport()
        {
            return _transport ??= NakamaRpcTransport.Create(_nakama.ToEndpoint(), new PlayerPrefsStore());
        }

        /// <summary>Appelée par <see cref="DeferredAccountService"/>, avertissement accepté seulement.</summary>
        private IAccountService ConnectAccount()
        {
            return UsesServer() ? new NakamaAccountService(Transport()) : (IAccountService)new OfflineAccountService();
        }

        private GameSession StartSession(Consent consent, IArWorldSource world, IBackend backend)
        {
            PlayerProfile profile = _runtime.Profile;
            var options = new GameSimulationOptions { TotalXp = profile?.Xp ?? 0, BestStreakScore = profile?.BestStreak ?? 0 };
            var session = new GameSession(consent, _balance, world, backend, (ulong)DateTime.UtcNow.Ticks, _presentation, options);
            session.AddListener(new SilentFeedback());
            session.Feedback = new FeedbackRouter(_balance.Robots, _balance.Safety, _player, _sounds);
            _views.Feedback = session.Feedback;
            _tierNotice = new TierNotice(_store, world.Tier);
            _models.Leaderboards = new LeaderboardScreen(backend);

            _models.Zone = () => ZoneInfo.From(session.Simulation, consent.LocationGranted, _balance.Spawn.ThreatDefaultWithoutLocation);
            // Une nouvelle session remplace l'escouade de la précédente (compte supprimé puis recréé).
            _squad?.Dispose();
            (_squad, _models.Squad) = (null, null);
            _models.Cell = () => session.Cell;
            if (UsesServer() && backend is RpcBackend)
            {
                // Jeton du socket : celui que SessionVault garde, faute du jeton renouvelé de Game.Net
                // (SessionTokenSource, PR #519 et #520 non fusionnées) : voir ISquadSessionTokens.
                NakamaEndpoint endpoint = _nakama.ToEndpoint();
                var vault = new SessionVault(new PlayerPrefsStore());
                var tokens = new VaultSessionTokens(() => vault.TryLoad(out string auth, out _) ? auth : string.Empty);
                _squad = new SquadRuntime(_balance, backend, Rig, world, new UriBuilder(endpoint.Scheme, endpoint.Host, endpoint.Port).Uri,
                    tokens, _presentation, profile?.Level ?? 1);
                _squad.Screen.Cell = () => session.Cell;
                _models.Squad = _squad.Screen;
            }

            return session;
        }
    }
}
