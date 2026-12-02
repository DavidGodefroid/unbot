using System;
using System.Linq;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Core.Tests.Robots;
using Xunit;
using Xunit.Abstractions;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Le jeu ne se fige pas : dix minutes jouées par le joueur simulé, où à chaque pas aucun robot ne
    /// reste immobile et sans ligne plus de 12 s (<see cref="LivenessMonitor"/>), et où il ne se passe
    /// jamais 3 minutes sans tir, robot détruit, mort ni nouveau groupe alors que des robots sont vivants
    /// ou qu'un groupe attend de la place pour apparaître, ni 3 minutes de groupe présent sans que personne
    /// soit touché.
    /// </summary>
    public class LivenessTests
    {
        private const double Minutes = 10;

        /// <summary>Durée maximale sans progrès, robots vivants.</summary>
        private const double StallLimitSeconds = 180;

        private readonly ITestOutputHelper _output;

        public LivenessTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static FakeWorldGeometry Room(string name)
        {
            return name == "salon" ? FakeWorldGeometry.LivingRoom()
                : name == "couloir" ? FakeWorldGeometry.Corridor()
                : FakeWorldGeometry.Street();
        }

        /// <summary>Joue une partie et rend son bilan ; échoue au premier pas qui viole un invariant.</summary>
        private static string Play(string room, ulong seed, FakeBackendMode mode, float aimErrorDegrees, long totalXp)
        {
            var world = new SimWorld(Room(room), seed, mode, options: new GameSimulationOptions { TotalXp = totalXp });
            world.PlayerOptions = new SimulatedPlayerOptions { AimErrorDegrees = aimErrorDegrees };
            string context = $"{room}, graine {seed}, {mode}, visée {aimErrorDegrees}°, {totalXp} XP";
            GameSimulation sim = world.Sim;
            var liveness = new LivenessMonitor(world.Geometry, SimWorld.Config.Robots, (float)GameSimulation.StepSeconds);
            uint lastProgress = 0;
            uint worstStall = 0;
            uint lastBlow = 0;
            uint worstStandoff = 0;
            world.AfterStep = () =>
            {
                bool fighting = sim.State == GameState.Combat;
                string? frozen = liveness.Observe(sim.Robots, world.Pose.Position, fighting);
                Assert.True(frozen == null, $"{context}, pas {sim.StepCount} : {frozen}");

                // Attendre un groupe n'est pas un gel ; attendre indéfiniment de la place pour qu'il apparaisse en est un.
                bool waiting = sim.Robots.All(robot => robot.State == RobotState.Destroyed) && sim.EncounterPhase != EncounterPhase.Placing;
                bool progress = !fighting || waiting;
                bool blow = sim.EncounterPhase != EncounterPhase.Active;
                foreach (GameEvent e in sim.Events)
                {
                    blow |= e.Kind == GameEventKind.RobotHit || e.Kind == GameEventKind.RobotDestroyed
                        || e.Kind == GameEventKind.PlayerDamaged || e.Kind == GameEventKind.PlayerDied;
                    progress |= e.Kind == GameEventKind.PlayerShot || e.Kind == GameEventKind.RobotShot || e.Kind == GameEventKind.RobotDestroyed
                        || e.Kind == GameEventKind.PlayerDied || e.Kind == GameEventKind.GroupStarted;
                }

                lastProgress = progress ? sim.StepCount : lastProgress;
                worstStall = Math.Max(worstStall, sim.StepCount - lastProgress);
                Assert.True(
                    worstStall <= SimWorld.Steps(StallLimitSeconds),
                    $"{context}, pas {sim.StepCount} : aucun tir, robot détruit, mort ni groupe depuis {StallLimitSeconds} s");

                // Des tirs ne suffisent pas : un face-à-face où personne n'est jamais touché est aussi un gel
                // (joueur collé au coin d'un meuble, dont chaque balle partait dans le meuble : 58 minutes).
                lastBlow = blow ? sim.StepCount : lastBlow;
                worstStandoff = Math.Max(worstStandoff, sim.StepCount - lastBlow);
                Assert.True(
                    worstStandoff <= SimWorld.Steps(StallLimitSeconds),
                    $"{context}, pas {sim.StepCount} : groupe présent, personne de touché depuis {StallLimitSeconds} s");
            };

            world.Play(SimWorld.Steps(Minutes * 60));

            Assert.True(world.Count(GameEventKind.RobotDestroyed) > 0, $"{context} : aucun robot détruit");
            return $"{context} : {world.Count(GameEventKind.GroupStarted)} groupes, {world.Count(GameEventKind.RobotDestroyed)} robots détruits, "
                + $"{world.Count(GameEventKind.PlayerDied)} morts, au plus {liveness.WorstSeconds:F1} s sans ligne ni déplacement, "
                + $"au plus {worstStall / (double)GameSimulation.StepsPerSecond:F1} s sans progrès, "
                + $"au plus {worstStandoff / (double)GameSimulation.StepsPerSecond:F1} s de face-à-face sans personne de touché";
        }

        [Theory]
        [InlineData(128ul, FakeBackendMode.Offline, 5f, 0L)]
        [InlineData(275ul, FakeBackendMode.Online, 1f, 13500L)]
        [InlineData(282ul, FakeBackendMode.Online, 1f, 13500L)]
        [InlineData(305ul, FakeBackendMode.Online, 5f, 0L)]
        public void Games_where_a_robot_used_to_freeze_behind_the_bookshelf_now_go_on(ulong seed, FakeBackendMode mode, float aim, long totalXp)
        {
            // Graines signalées par la relecture. Avant correction : Soldat n° 2 figé du pas 1409 à la fin
            // (graine 128), Brute figée 5 minutes à 5 cm de sa ligne de tir (graine 275) : ce test échoue
            // alors sur ces deux graines. La graine 282 ne se figeait pas avec les graines dérivées de ce
            // banc d'essai ; elle reste ici comme troisième partie de niveau 10. Graine 305 : face-à-face de
            // 58 minutes, le joueur simulé collé au coin de la bibliothèque tirait dans la bibliothèque.
            _output.WriteLine(Play("salon", seed, mode, aim, totalXp));
        }

        /// <summary>Douze graines par pièce : en ligne et hors ligne, visée à 1° et à 5°, niveau 1 et niveau 10.</summary>
        [Theory]
        [InlineData("salon")]
        [InlineData("couloir")]
        [InlineData("rue")]
        public void Twelve_ten_minute_games_per_room_never_stall(string room)
        {
            for (ulong seed = 201; seed <= 212; seed++)
            {
                FakeBackendMode mode = seed % 2 == 0 ? FakeBackendMode.Online : FakeBackendMode.Offline;
                float aim = seed % 4 < 2 ? 1f : 5f;
                long totalXp = seed % 3 == 0 ? 13500 : 0;
                _output.WriteLine(Play(room, seed, mode, aim, totalXp));
            }
        }
    }
}
