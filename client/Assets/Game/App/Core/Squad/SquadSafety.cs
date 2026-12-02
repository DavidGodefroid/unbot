using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Pauses de sécurité, pause du joueur et rappel de pause pendant une escouade (section 7), quand la
    /// simulation solo est figée. Les règles restent celles de <c>Game.Core</c> : le moniteur de sécurité
    /// (<c>SafetyMonitor</c>) étant interne à <c>GameSimulation</c>, une simulation dédiée tourne ici,
    /// sur une géométrie sans sol détecté (elle ne quitte jamais le scan, donc ne fait apparaître aucun
    /// robot) et sans backend (aucun appel réseau) : seules sa pause et ses rappels servent. Le
    /// <see cref="Hud"/> lit la pause sur elle et le combat sur la session d'escouade.
    /// API souhaitée dans <c>Game.Core</c> pour s'en passer : un <c>SafetyMonitor</c> public
    /// (<c>Update(IPlayerPose, float dt, bool resume)</c>, <c>Reason</c>, <c>IsPaused</c>) et le décompte du
    /// rappel de pause (<c>BreakReminderMinutes</c>) hors de <c>GameSimulation</c>.
    /// </summary>
    public sealed class SquadSafety
    {
        private readonly InputMapper _input = new InputMapper();

        public SquadSafety(BalanceConfig config, IWorldGeometry geometry, IPlayerPose pose, PresentationSettings settings)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _ = geometry ?? throw new ArgumentNullException(nameof(geometry));
            Simulation = new GameSimulation(config, new FloorlessGeometry(geometry), pose ?? throw new ArgumentNullException(nameof(pose)), 1UL, new NoBackend());
            Hud = new HudModel(config, settings ?? throw new ArgumentNullException(nameof(settings)), Simulation, geometry, pose);
        }

        /// <summary>Simulation dédiée à la sécurité : toujours au scan, jamais en combat.</summary>
        public GameSimulation Simulation { get; }

        /// <summary>HUD d'escouade : brancher <see cref="HudModel.Squad"/>.</summary>
        public HudModel Hud { get; }

        /// <summary>Pause demandée par le joueur (bouton pause, arrière-plan).</summary>
        public bool UserPaused { get; private set; }

        /// <summary>Le joueur ne joue pas : pause du joueur ou de sécurité.</summary>
        public bool Paused => UserPaused || Simulation.State == GameState.Paused;

        public PauseReason Reason => Simulation.PauseReason;

        /// <summary>Bouton pause : comme en solo, il ne lève jamais une pause de sécurité.</summary>
        public void TogglePause() => UserPaused = !UserPaused;

        /// <summary>Arrière-plan : pause du joueur, levée seulement par lui.</summary>
        public void Suspend() => UserPaused = true;

        /// <summary>« Reprendre » : lève la pause du joueur, et celle de sécurité si sa cause a cessé.</summary>
        public void Resume()
        {
            UserPaused = false;
            if (Simulation.State != GameState.Paused || Hud.CanResume)
            {
                _input.PressResume();
            }
        }

        /// <summary>Une image : la sécurité avance du temps réel ; le HUD est mis à jour.</summary>
        public void Tick(double deltaSeconds, float verticalFovDegrees)
        {
            float dt = double.IsNaN(deltaSeconds) ? 0f : (float)Math.Max(0d, deltaSeconds);
            if (UserPaused)
            {
                _input.ClearEdges();
                Hud.Update(null, dt, true, verticalFovDegrees);
                return;
            }

            Simulation.Advance(dt, _input.TakeStep());
            Hud.Update(Simulation.Events, dt, false, verticalFovDegrees);
            Simulation.ClearEvents();
        }

        /// <summary>La géométrie du téléphone, sans sol détecté : la simulation reste au scan.</summary>
        private sealed class FloorlessGeometry : IWorldGeometry
        {
            private readonly IWorldGeometry _inner;

            public FloorlessGeometry(IWorldGeometry inner) => _inner = inner;

            public float PlayableArea => 0f;

            public float DetectedFloorArea => 0f;

            public float NavCellSize => _inner.NavCellSize;

            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit) => _inner.Raycast(origin, direction, maxDistance, out hit);

            public bool IsLineClear(Vector3 a, Vector3 b) => _inner.IsLineClear(a, b);

            public bool IsOccupied(Vector3 position) => _inner.IsOccupied(position);

            public bool IsWalkable(Vector3 position) => _inner.IsWalkable(position);

            public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results) => 0;

            public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => 0;
        }

        /// <summary>Aucun serveur : la simulation de sécurité n'appelle jamais le réseau.</summary>
        private sealed class NoBackend : IBackend
        {
            public bool IsOnline => false;

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => Offline<PlayerProfile>();

            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => Offline<CellInfo>();

            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => Offline<Encounter>();

            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => Offline<EncounterReward>();

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Offline<SquadTicket>();

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Offline<SquadTicket>();

            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => Offline<LeaderboardPage>();

            private static Task<BackendResult<T>> Offline<T>()
                where T : class => Task.FromResult(BackendResult<T>.Failure(BackendErrorCode.Offline, "simulation de sécurité"));
        }
    }
}
