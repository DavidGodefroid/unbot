using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;

namespace Game.Presentation.Tests
{
    /// <summary>Banc d'essai des modèles d'affichage : vraie simulation, vrais réglages de
    /// <c>balance/</c>, monde et serveur simulés de <c>Game.Core.Testing</c>.</summary>
    internal sealed class SimRig
    {
        public static readonly BalanceConfig Balance = LoadBalance(null);

        public SimRig(
            FakeWorldGeometry geometry,
            FakeBackendMode mode = FakeBackendMode.Online,
            GameSimulationOptions options = null,
            BalanceConfig config = null)
        {
            Config = config ?? Balance;
            Geometry = geometry;
            Pose = new FakePlayerPose(geometry.PlayerPosition);
            geometry.Follow(Pose);
            Backend = new FakeBackend(Config, 1001, options?.TotalXp ?? 0) { Mode = mode };
            Sim = new GameSimulation(Config, geometry, Pose, 1UL, Backend, options);
            Hud = new HudModel(Config, Settings, Sim, geometry, Pose);
        }

        public BalanceConfig Config { get; }

        public FakeWorldGeometry Geometry { get; }

        public FakePlayerPose Pose { get; }

        public FakeBackend Backend { get; }

        public GameSimulation Sim { get; }

        public PresentationSettings Settings { get; } = new PresentationSettings();

        public HudModel Hud { get; }

        public float Fov { get; set; } = 60f;

        public bool UserPaused { get; set; }

        /// <summary>Appelé après chaque pas avec ses événements, avant que la file soit vidée.</summary>
        public Action<IReadOnlyList<GameEvent>> AfterStep { get; set; }

        /// <summary>Tous les événements émis depuis le début.</summary>
        public List<GameEvent> Log { get; } = new List<GameEvent>();

        /// <summary>Réglages de <c>balance/</c>, avec un remplacement de texte facultatif dans un fichier.</summary>
        public static BalanceConfig LoadBalance(Func<string, string, string> edit)
        {
            string directory = FindBalance();
            return BalanceLoader.Load(file =>
            {
                string text = File.ReadAllText(Path.Combine(directory, file));
                return edit == null ? text : edit(file, text);
            });
        }

        /// <summary>Racine du dépôt : le dossier qui contient <c>balance/</c>.</summary>
        public static string Root() => Path.GetDirectoryName(FindBalance());

        public static int Steps(double seconds) => (int)Math.Round(seconds * GameSimulation.StepsPerSecond);

        /// <summary>Un pas de simulation, puis la mise à jour du HUD avec les événements du pas.</summary>
        public void Step(PlayerInput input = default)
        {
            Backend.AdvanceStep();
            Sim.Step(input);
            Log.AddRange(Sim.Events);
            Hud.Update(Sim.Events, (float)GameSimulation.StepSeconds, UserPaused, Fov);
            AfterStep?.Invoke(Sim.Events);
            Sim.ClearEvents();
        }

        public bool StepUntil(Func<bool> condition, double maxSeconds, PlayerInput input = default)
        {
            for (int i = Steps(maxSeconds); i > 0 && !condition(); i--)
            {
                Step(input);
            }

            return condition();
        }

        public Robot Robot(uint id)
        {
            foreach (Robot robot in Sim.Robots)
            {
                if (robot.Id == id)
                {
                    return robot;
                }
            }

            return null;
        }

        private static string FindBalance()
        {
            foreach (string start in new[] { Path.GetDirectoryName(ThisFile()), Environment.GetEnvironmentVariable("UNBOT_ROOT"), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (DirectoryInfo dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "balance");
                    if (File.Exists(Path.Combine(candidate, BalanceLoader.PlayerFile)))
                    {
                        return candidate;
                    }
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable : lancer depuis le dépôt ou définir UNBOT_ROOT.");
        }

        /// <summary>Chemin de ce fichier à la compilation : <c>balance/</c> est retrouvé depuis le dépôt
        /// qui contient la source, quel que soit le dossier où l'hôte de test démarre.</summary>
        private static string ThisFile([CallerFilePath] string path = "") => path;
    }
}
