using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Banc d'essai de la boucle de simulation : vraie configuration de balance/, monde
    /// synthétique, serveur simulé, pas fixe. Garde tous les événements émis.</summary>
    internal sealed partial class SimWorld
    {
        public static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private readonly ulong _seed;

        /// <param name="geometry">Monde ; le joueur part de sa <c>PlayerPosition</c>, ou de <paramref name="start"/>.</param>
        /// <param name="seed">Graine de la simulation ; le serveur et le joueur simulés en dérivent la leur.</param>
        /// <param name="backend">Serveur, par défaut un <see cref="FakeBackend"/> en ligne.</param>
        /// <param name="config">Réglages, par défaut ceux de <c>balance/</c> ; un test peut en changer une valeur.</param>
        public SimWorld(
            FakeWorldGeometry geometry,
            ulong seed = 1,
            FakeBackendMode mode = FakeBackendMode.Online,
            Vector3? start = null,
            GameSimulationOptions? options = null,
            IBackend? backend = null,
            BalanceConfig? config = null)
        {
            _seed = seed;
            Balance = config ?? Config;
            Geometry = geometry;
            if (start.HasValue)
            {
                geometry.PlayerPosition = start.Value;
            }

            Pose = new FakePlayerPose(geometry.PlayerPosition);
            Backend = new FakeBackend(Balance, seed + 1000, options?.TotalXp ?? 0) { Mode = mode };
            Sim = new GameSimulation(Balance, geometry, Pose, seed, backend ?? Backend, options);
        }

        /// <summary>Réglages de ce banc d'essai : ceux de <c>balance/</c> sauf demande contraire.</summary>
        public BalanceConfig Balance { get; }

        public FakeWorldGeometry Geometry { get; }

        public FakePlayerPose Pose { get; }

        /// <summary>Serveur simulé ; inutilisé si le test a fourni le sien.</summary>
        public FakeBackend Backend { get; }

        public GameSimulation Sim { get; }

        /// <summary>Tous les événements émis depuis le début, dans l'ordre.</summary>
        public List<GameEvent> Log { get; } = new List<GameEvent>();

        /// <summary>Appelé après chaque pas, avant que la file d'événements soit vidée.</summary>
        public Action? AfterStep { get; set; }

        public static int Steps(double seconds) => (int)Math.Round(seconds * GameSimulation.StepsPerSecond);

        /// <summary>Place le joueur ici, immobile, et le dit à la géométrie.</summary>
        public void Teleport(float x, float z, float y = 1.6f)
        {
            Pose.Position = new Vector3(x, y, z);
            Pose.Velocity = Vector3.Zero;
            Geometry.PlayerPosition = Pose.Position;
        }

        /// <summary>Un pas avec cette entrée.</summary>
        public void Step(PlayerInput input = default)
        {
            Backend.AdvanceStep();
            Sim.Step(input);
            Collect();
        }

        public void Step(int count, PlayerInput input = default)
        {
            for (int i = 0; i < count; i++)
            {
                Step(input);
            }
        }

        /// <summary>Avance jusqu'à ce que la condition soit vraie ; rend faux si le temps imparti est écoulé.</summary>
        public bool StepUntil(Func<bool> condition, double maxSeconds, PlayerInput input = default)
        {
            for (int i = Steps(maxSeconds); i > 0 && !condition(); i--)
            {
                Step(input);
            }

            return condition();
        }

        public int Count(GameEventKind kind) => Of(kind).Count;

        public List<GameEvent> Of(GameEventKind kind) => Log.FindAll(e => e.Kind == kind);

        private void Collect()
        {
            Log.AddRange(Sim.Events);
            AfterStep?.Invoke();
            Sim.ClearEvents();
        }
    }
}
