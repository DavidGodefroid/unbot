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
            options = options ?? new GameSimulationOptions();
            options.DeviceTier = world.Tier;
            if (!consent.LocationGranted)
            {
                options.Cell = string.Empty;
            }

            Simulation = new GameSimulation(config, world.Geometry, world.Pose, seed, backend, options);
            _clock = new FixedStepClock(GameSimulation.StepSeconds, options.MaxStepsPerAdvance);
            Hud = new HudModel(config, Settings, Simulation, world.Geometry, world.Pose);
            Threats = new ThreatIndicators(Settings);
            Robots = new RobotViewModel(config.Robots);
            Robots.Capture(Simulation.Robots, world.Pose.Position);
        }

        public GameSimulation Simulation { get; }

        public PresentationSettings Settings { get; }

        public HudModel Hud { get; }

        public ThreatIndicators Threats { get; }

        public RobotViewModel Robots { get; }

        /// <summary>Objets au sol à afficher (trousses, caisses).</summary>
        public IReadOnlyList<PickupEvent> Pickups => Simulation.Pickups;

        /// <summary>Part du pas suivant déjà écoulée, pour interpoler l'affichage.</summary>
        public float Alpha => _clock.Alpha;

        /// <summary>Pause demandée par le joueur (bouton pause) : la simulation ne reçoit plus de temps.</summary>
        public bool UserPaused { get; set; }

        public void AddListener(IGameEventListener listener)
        {
            _listeners.Add(listener ?? throw new ArgumentNullException(nameof(listener)));
        }

        /// <summary>Une image de rendu.</summary>
        /// <returns>Nombre de pas de simulation exécutés.</returns>
        public int Tick(double deltaSeconds, in RawInput raw, ViewFrustum frustum)
        {
            IPlayerPose pose = _world.Pose;
            if (UserPaused)
            {
                // Rien n'avance ; seule la reprise demandée par le bouton pause compte.
                _input.ClearEdges();
                Hud.Update(null, 0f, true, frustum.VerticalFovDegrees);
                return 0;
            }

            _input.Frame(raw);
            int steps = _clock.Accumulate(deltaSeconds);
            for (int i = 0; i < steps; i++)
            {
                Simulation.Advance(GameSimulation.StepSeconds, _input.TakeStep());
                IReadOnlyList<GameEvent> events = Simulation.Events;
                Hud.Update(events, (float)GameSimulation.StepSeconds, false, frustum.VerticalFovDegrees);
                Threats.Update(Simulation.Robots, events, pose.Position, pose.Rotation, frustum, (float)GameSimulation.StepSeconds);
                Robots.Capture(Simulation.Robots, pose.Position);
                for (int e = 0; e < events.Count; e++)
                {
                    GameEvent gameEvent = events[e];
                    for (int l = 0; l < _listeners.Count; l++)
                    {
                        _listeners[l].OnGameEvent(gameEvent);
                    }
                }

                Simulation.ClearEvents();
            }

            if (steps == 0)
            {
                // Les flèches suivent la caméra à chaque image, même sans pas.
                Threats.Update(Simulation.Robots, null, pose.Position, pose.Rotation, frustum, 0f);
            }

            return steps;
        }
    }
}
