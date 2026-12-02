using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Tout ce qui tourne à chaque image ou à chaque pas dans la présentation n'alloue rien : modèle du
    /// HUD, flèches de menace, HUD de combat, robots affichés, fil de la série (classement des kills,
    /// file des messages), routage des sons. Les événements sont ceux d'une vraie partie (robots,
    /// tirs, dégâts, objets, niveau, mort), rejoués après un échauffement. Les mêmes cas passent dans
    /// Unity par <c>Is.Not.AllocatingGCMemory()</c> (<c>PerFrameAllocationEditModeTests</c>).
    /// </summary>
    public sealed class PerFrameAllocationTests
    {
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);

        /// <summary>Sortie qui compte sans rien garder.</summary>
        private sealed class Counter : IFeedbackOutput
        {
            public int Played { get; private set; }

            public void Play(in FeedbackCue cue) => Played++;
        }

        /// <summary>Un travail d'image et son nom, échauffé (compilation, initialisations, capacités).</summary>
        public static IEnumerable<(string Name, Action Frame)> Scenarios()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            var rig = new SimRig(room, options: new GameSimulationOptions { TotalXp = SimRig.Balance.Progression.XpPerLevelFactor - 1 });
            var player = new SimulatedPlayer(rig.Sim, rig.Pose, rig.Geometry, rig.Config, 5);
            rig.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Soldier }, WeaponId.AssaultRifle);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 10));
            for (int i = SimRig.Steps(60); i > 0 && rig.Sim.EncounterPhase == EncounterPhase.Active; i--)
            {
                rig.Step(player.Next());
            }

            // Plus de défense : des tirs de robots, des dégâts, la mort.
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier, RobotType.Soldier });
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Recovering, 240));
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier, RobotType.Marksman });
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Robots.Count > 0 && rig.Sim.Phase == GameState.Combat, 120));

            GameEvent[] events = rig.Log.ToArray();
            foreach (GameEventKind kind in new[] { GameEventKind.RobotDestroyed, GameEventKind.PlayerShot, GameEventKind.RobotShot, GameEventKind.PlayerDamaged, GameEventKind.LevelUp, GameEventKind.PlayerDied })
            {
                Assert.IsTrue(events.Any(e => e.Kind == kind), $"partie sans {kind}");
            }

            IReadOnlyList<Robot> robots = rig.Sim.Robots;
            Vector3 eye = rig.Pose.Position;
            Quaternion look = rig.Pose.Rotation;
            const float step = (float)GameSimulation.StepSeconds;

            var hud = new HudModel(rig.Config, rig.Settings, rig.Sim, rig.Geometry, rig.Pose);
            var threats = new ThreatIndicators(rig.Settings);
            var combat = new CombatHud(rig.Config, rig.Settings, rig.Sim);
            var display = new RobotViewModel(rig.Config.Robots);
            var streak = new StreakFeed(rig.Settings, rig.Sim);
            var output = new Counter();
            var router = new FeedbackRouter(rig.Config.Robots, rig.Config.Safety, new PlayerSettings(), output);
            bool reloading = false;
            var scenarios = new List<(string, Action)>();
            void Add(string name, Action frame) => scenarios.Add((name, frame));
            Add("témoin, sans travail", () => { });
            Add("HudModel.Update", () => hud.Update(events, step, false, 60f));
            Add("ThreatIndicators.Update", () => threats.Update(robots, events, eye, look, Portrait, step));
            Add("CombatHud.Update", () => combat.Update(eye, look, Portrait));
            Add("RobotViewModel.Capture", () => display.Capture(robots, eye));
            var rigs = RobotModelsTests.Types.Select(t => new AnimatorRig(t)).ToArray();
            RobotState[] states = { RobotState.Arriving, RobotState.Advancing, RobotState.InCover, RobotState.Aiming, RobotState.Firing, RobotState.Destroyed };
            int tick = 0;
            Add("RobotAnimator.Update et RobotEffects.Update (largage, marche, couverture, visée, tir, destruction)", () =>
            {
                tick++;
                RobotState state = states[(tick / 20) % states.Length];
                for (int i = 0; i < rigs.Length; i++)
                {
                    Vector3 at = rigs[i].Home + new Vector3(0f, 0f, state == RobotState.Advancing ? tick * 0.03f : 0f);
                    rigs[i].Step(state, (tick % 20) * AnimatorRig.Frame, at, aim: 0.5f, health: rigs[i].Config.Health - (tick % 7));
                }
            });
            Add("StreakFeed.Update (Rank, file des messages)", () => streak.Update(events, step));
            Add("FeedbackRouter.Route (Emit)", () =>
            {
                for (int i = 0; i < events.Length; i++)
                {
                    router.Route(events[i], robots);
                }

                router.ObserveReload(reloading = !reloading);
                router.ObservePause(reloading);
            });

            foreach ((string _, Action frame) in scenarios)
            {
                for (int i = 0; i < 300; i++)
                {
                    frame();
                }
            }

            Assert.Greater(output.Played, 0, "aucun son routé");
            return scenarios;
        }

        [Test]
        public void Every_per_frame_presentation_update_allocates_nothing()
        {
            (string Name, Action Frame)[] scenarios = Scenarios().ToArray();
            var allocated = new long[scenarios.Length];
            // Premier appel du compteur : il alloue lui-même (24 octets observés sur .NET 10).
            _ = GC.GetAllocatedBytesForCurrentThread();
            for (int s = 0; s < scenarios.Length; s++)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 200; i++)
                {
                    scenarios[s].Frame();
                }

                allocated[s] = GC.GetAllocatedBytesForCurrentThread() - start;
            }

            for (int s = 0; s < scenarios.Length; s++)
            {
                Assert.AreEqual(0L, allocated[s], scenarios[s].Name);
            }
        }
    }
}
