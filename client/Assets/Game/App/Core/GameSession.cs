using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Spawning;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Composition pure de la boucle de jeu M2 : la simulation de <c>Game.Core</c>, les modèles
    /// d'affichage de <c>Game.Presentation</c> et les écouteurs d'événements. Elle n'existe
    /// qu'avec un <see cref="Consent"/> (avertissement accepté, caméra accordée).
    /// </summary>
    /// <remarks>
    /// Chaque image, <see cref="Tick"/> enregistre les boutons, compte les pas de 1/30 s dus
    /// (<see cref="FixedStepClock"/>, même règle qu'<c>Advance</c>) et exécute chacun par
    /// <c>GameSimulation.Advance(StepSeconds)</c>, pour lire les robots après chaque pas :
    /// l'affichage interpole entre les deux derniers (<see cref="Alpha"/>). Les fronts d'entrée
    /// vont au premier pas seulement (<see cref="InputMapper"/>). La pause du joueur gèle tout.
    /// </remarks>
    public sealed class GameSession
    {
        private readonly IArWorldSource _world;
        private readonly FixedStepClock _clock;
        private readonly InputMapper _input = new InputMapper();
        private readonly List<IGameEventListener> _listeners = new List<IGameEventListener>();

        public GameSession(
            Consent consent,
            BalanceConfig config,
            IArWorldSource world,
            IBackend backend,
            ulong seed,
            PresentationSettings settings = null,
            GameSimulationOptions options = null)
        {
            _ = consent ?? throw new ArgumentNullException(nameof(consent), "Pas de session avant l'avertissement et la caméra.");
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            if (!world.IsReady)
            {
                throw new InvalidOperationException("Le monde AR n'est pas prêt.");
            }

            Settings = settings ?? new PresentationSettings();
            options = CopyOptions(options ?? new GameSimulationOptions());
            options.DeviceTier = world.Tier;
            if (!consent.LocationGranted)
            {
                options.Cell = string.Empty;
            }

            Cell = options.Cell ?? string.Empty;
            Simulation = new GameSimulation(config, world.Geometry, world.Pose, seed, backend, options);
            _clock = new FixedStepClock(GameSimulation.StepSeconds, options.MaxStepsPerAdvance);
            Hud = new HudModel(config, Settings, Simulation, world.Geometry, world.Pose);
            Threats = new ThreatIndicators(Settings);
            Combat = new CombatHud(config, Settings, Simulation);
            Streak = new StreakFeed(Settings, Simulation);
            Robots = new RobotViewModel(config.Robots);
            Robots.Capture(Simulation.Robots, world.Pose.Position);
        }

        public GameSimulation Simulation { get; }

        /// <summary>Cellule de la session : celle des options, vide sans localisation. L'escouade passe la
        /// même à <c>rpc_create_squad</c>.</summary>
        public string Cell { get; }

        public PresentationSettings Settings { get; }

        public HudModel Hud { get; }

        public ThreatIndicators Threats { get; }

        public RobotViewModel Robots { get; }

        /// <summary>Armes, zoom, marqueurs d'objets, vague (HUD complet de l'annexe C).</summary>
        public CombatHud Combat { get; }

        /// <summary>Messages brefs et meilleurs kills de la série.</summary>
        public StreakFeed Streak { get; }

        /// <summary>Routage des sons et de l'haptique ; aucun si nul.</summary>
        public FeedbackRouter Feedback { get; set; }

        /// <summary>Objets au sol à afficher (trousses, caisses).</summary>
        public IReadOnlyList<PickupEvent> Pickups => Simulation.Pickups;

        /// <summary>Part du pas suivant déjà écoulée, pour interpoler l'affichage.</summary>
        public float Alpha => _clock.Alpha;

        /// <summary>Temps de jeu de la dernière image, pour animer les robots : zéro en pause (du
        /// joueur ou de sécurité), la durée de l'image sinon.</summary>
        public float AnimationSeconds { get; private set; }

        /// <summary>Pause demandée par le joueur (bouton pause) : la simulation ne reçoit plus de temps.</summary>
        public bool UserPaused { get; private set; }

        /// <summary>Copie des options : celles reçues par le constructeur ne sont jamais modifiées.
        /// Toutes les propriétés publiques sont recopiées (un test le vérifie par réflexion).</summary>
        public static GameSimulationOptions CopyOptions(GameSimulationOptions options)
        {
            _ = options ?? throw new ArgumentNullException(nameof(options));
            return new GameSimulationOptions
            {
                LocalPlayerId = options.LocalPlayerId,
                Cell = options.Cell,
                DeviceTier = options.DeviceTier,
                TotalXp = options.TotalXp,
                BestStreakScore = options.BestStreakScore,
                MaxStepsPerAdvance = options.MaxStepsPerAdvance,
                BackendTimeoutSeconds = options.BackendTimeoutSeconds,
                SpawnRetrySeconds = options.SpawnRetrySeconds,
                RedeliveryRetrySeconds = options.RedeliveryRetrySeconds,
                RedeliveryRetries = options.RedeliveryRetries,
                Robots = options.Robots,
                CancellationToken = options.CancellationToken,
            };
        }

        /// <summary>Bouton pause du HUD de combat : met en pause, ou lève la pause du joueur. Il ne
        /// lève jamais une pause de sécurité (section 7 : reprise manuelle, par « Reprendre ») : deux
        /// appuis rapides sur le bouton pause pendant une pause de vitesse laissent le jeu en pause.</summary>
        public void TogglePause()
        {
            UserPaused = !UserPaused;
        }

        /// <summary>L'application passe en arrière-plan (appel, écran verrouillé) : pause du joueur,
        /// levée seulement par « Reprendre » ou le bouton pause à son retour, jamais d'elle-même.</summary>
        public void Suspend()
        {
            UserPaused = true;
        }

        /// <summary>
        /// Bouton « Reprendre » de l'écran de pause : UN appui suffit, quelle que soit la pause. Il
        /// lève la pause du joueur et, si le HUD permet la reprise (<see cref="HudModel.CanResume"/> :
        /// suivi et lumière revenus, vitesse retombée sous le seuil), remet un front de reprise au
        /// prochain pas, que la simulation applique à la pause de sécurité. Sinon aucun front n'est
        /// donné : un appui fait pendant que la cause dure ne reprend rien, ni maintenant ni plus tard.
        /// </summary>
        public void Resume()
        {
            UserPaused = false;
            if (Simulation.State != GameState.Paused || Hud.CanResume)
            {
                _input.PressResume();
            }
        }

        public void AddListener(IGameEventListener listener)
        {
            _listeners.Add(listener ?? throw new ArgumentNullException(nameof(listener)));
        }

        /// <summary>Une image de rendu.</summary>
        /// <returns>Nombre de pas de simulation exécutés.</returns>
        public int Tick(double deltaSeconds, in RawInput raw, ViewFrustum frustum)
        {
            IPlayerPose pose = _world.Pose;
            AnimationSeconds = 0f;
            if (UserPaused)
            {
                // Rien n'avance ; seule la reprise demandée par le bouton pause compte. Le HUD reçoit
                // le temps réel : le temps passé sous le seuil de vitesse avant « Reprendre » compte.
                _input.ClearEdges();
                _world.HoldTier(Simulation.Phase != GameState.Scanning);
                Hud.Update(null, double.IsNaN(deltaSeconds) ? 0f : (float)Math.Max(0d, deltaSeconds), true, frustum.VerticalFovDegrees);
                Feedback?.ObservePause(true);
                return 0;
            }

            _input.Frame(raw, Combat.ZoomAvailable);
            int steps = _clock.Accumulate(deltaSeconds);
            for (int i = 0; i < steps; i++)
            {
                Simulation.Advance(GameSimulation.StepSeconds, _input.TakeStep());
                IReadOnlyList<GameEvent> events = Simulation.Events;
                Hud.Update(events, (float)GameSimulation.StepSeconds, false, frustum.VerticalFovDegrees);
                Threats.Update(Simulation.Robots, events, pose.Position, pose.Rotation, frustum, (float)GameSimulation.StepSeconds);
                Robots.Capture(Simulation.Robots, pose.Position);
                Streak.Update(events, (float)GameSimulation.StepSeconds);
                for (int e = 0; e < events.Count; e++)
                {
                    GameEvent gameEvent = events[e];
                    if (gameEvent.Kind == GameEventKind.RobotHit)
                    {
                        // L'impact se place là où la balle a touché, et sur le point faible ou non.
                        Robots.ObserveHit(gameEvent.Id, gameEvent.Position, gameEvent.Flag);
                    }

                    Feedback?.Route(gameEvent, Simulation.Robots);
                    for (int l = 0; l < _listeners.Count; l++)
                    {
                        _listeners[l].OnGameEvent(gameEvent);
                    }
                }

                Simulation.ClearEvents();
            }

            if (steps == 0)
            {
                // Le HUD (sortie de pause) et les flèches (suivent la caméra) à chaque image, même sans pas.
                Hud.Update(null, 0f, false, frustum.VerticalFovDegrees);
                Threats.Update(Simulation.Robots, null, pose.Position, pose.Rotation, frustum, 0f);
            }

            // Le niveau d'appareil (source de la grille) ne bascule qu'au scan, jamais en pleine partie.
            _world.HoldTier(Simulation.Phase != GameState.Scanning);
            Combat.Update(pose.Position, pose.Rotation, frustum);
            Feedback?.ObserveReload(Simulation.IsReloading);
            Feedback?.ObservePause(Simulation.State == GameState.Paused);
            AnimationSeconds = Simulation.State == GameState.Paused || double.IsNaN(deltaSeconds) ? 0f : (float)Math.Max(0d, deltaSeconds);
            return steps;
        }
    }
}
