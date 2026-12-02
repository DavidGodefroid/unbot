using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;

namespace Game.App.Tests
{
    /// <summary>Banc d'essai de bout en bout pur : <see cref="GameSession"/> sur le monde, la pose et
    /// le serveur simulés de <c>Game.Core.Testing</c>, vrais réglages de <c>balance/</c>, à 60 images/s.</summary>
    internal sealed class SessionRig : IGameEventListener
    {
        public const double Frame = 1.0 / 60.0;
        public static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);
        public static readonly BalanceConfig Balance = LoadBalance();

        /// <param name="geometry">Monde simulé.</param>
        /// <param name="mode">Mode du <see cref="FakeBackend"/>.</param>
        /// <param name="backend">Backend de la session à la place du <see cref="FakeBackend"/>.</param>
        public SessionRig(FakeWorldGeometry geometry, FakeBackendMode mode = FakeBackendMode.Online, IBackend backend = null)
        {
            Geometry = geometry;
            Pose = new FakePlayerPose(geometry.PlayerPosition);
            geometry.Follow(Pose);
            Backend = new FakeBackend(Balance, 1001) { Mode = mode };
            World = new FakeArWorld(geometry, Pose);
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "test");
            flow.Start(cameraAlreadyGranted: false);
            flow.AcceptWarning(cameraAlreadyGranted: false);
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(true);
            Session = new GameSession(flow.Consent, Balance, World, backend ?? Backend, 1UL);
            Session.AddListener(this);
        }

        public FakeWorldGeometry Geometry { get; }

        public FakePlayerPose Pose { get; }

        public FakeBackend Backend { get; }

        public FakeArWorld World { get; }

        public GameSession Session { get; }

        public GameSimulation Sim => Session.Simulation;

        public List<GameEvent> Log { get; } = new List<GameEvent>();

        /// <summary>Appelé avant chaque image (déplacer le joueur, viser).</summary>
        public Action BeforeFrame { get; set; }

        public void OnGameEvent(in GameEvent gameEvent) => Log.Add(gameEvent);

        public int Tick(RawInput raw = default)
        {
            BeforeFrame?.Invoke();
            return Session.Tick(Frame, raw, Portrait);
        }

        public bool TickUntil(Func<bool> condition, double maxSeconds, RawInput raw = default)
        {
            for (int i = (int)Math.Round(maxSeconds / Frame); i > 0 && !condition(); i--)
            {
                Tick(raw);
            }

            return condition();
        }

        public int Count(GameEventKind kind, int from = 0)
        {
            int count = 0;
            for (int i = from; i < Log.Count; i++)
            {
                count += Log[i].Kind == kind ? 1 : 0;
            }

            return count;
        }

        /// <summary>Met le joueur debout sur la case libre la plus proche qui vérifie la condition,
        /// à 1,5 m au moins de <paramref name="awayFrom"/>. Rend faux s'il n'y en a pas.</summary>
        public bool MoveTo(Func<Vector3, bool> condition, Vector3 awayFrom)
        {
            Vector3 from = Pose.Position;
            Vector3? best = null;
            for (float z = -2.5f; z < 2.6f; z += 0.1f)
            {
                for (float x = -2.3f; x < 2.4f; x += 0.1f)
                {
                    var spot = new Vector3(x, 1.6f, z);
                    if (Geometry.IsWalkable(spot) && condition(spot) && Vector3.Distance(spot, new Vector3(awayFrom.X, 1.6f, awayFrom.Z)) >= 1.5f
                        && (best == null || Vector3.Distance(spot, from) < Vector3.Distance(best.Value, from)))
                    {
                        best = spot;
                    }
                }
            }

            if (best.HasValue)
            {
                Pose.Position = best.Value;
                Pose.Velocity = Vector3.Zero;
            }

            return best.HasValue;
        }

        private static BalanceConfig LoadBalance()
        {
            foreach (string start in new[] { Path.GetDirectoryName(ThisFile()), Environment.GetEnvironmentVariable("UNBOT_ROOT"), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (DirectoryInfo dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "balance");
                    if (File.Exists(Path.Combine(candidate, BalanceLoader.PlayerFile)))
                    {
                        return BalanceLoader.Load(file => File.ReadAllText(Path.Combine(candidate, file)));
                    }
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable : lancer depuis le dépôt ou définir UNBOT_ROOT.");
        }

        /// <summary>Chemin de ce fichier à la compilation : <c>balance/</c> est retrouvé depuis le dépôt
        /// qui contient la source, quel que soit le dossier où l'hôte de test démarre.</summary>
        private static string ThisFile([CallerFilePath] string path = "") => path;

        internal sealed class FakeArWorld : IArWorldSource
        {
            private readonly Func<bool> _ready;

            public FakeArWorld(IWorldGeometry geometry, IPlayerPose pose, Func<bool> ready = null)
            {
                Geometry = geometry;
                Pose = pose;
                _ready = ready;
            }

            public bool IsReady => _ready == null || _ready();

            public IWorldGeometry Geometry { get; }

            public IPlayerPose Pose { get; }

            public DeviceTier Tier => DeviceTier.A;

            /// <summary>Dernière valeur reçue par <see cref="HoldTier"/>.</summary>
            public bool TierHeld { get; private set; }

            public void HoldTier(bool hold) => TierHeld = hold;

            public Vector3 ToScene(Vector3 game) => game;
        }
    }
}
