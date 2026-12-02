using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Critère de sortie du jalon M1 (section 10) : « Un joueur simulé termine une rencontre.
    /// Même graine et mêmes entrées donnent le même résultat. »</summary>
    public class EndToEndTests
    {
        private static FakeWorldGeometry Room(string name)
        {
            return name == "salon" ? FakeWorldGeometry.LivingRoom()
                : name == "couloir" ? FakeWorldGeometry.Corridor()
                : FakeWorldGeometry.Street();
        }

        /// <summary>Empreinte de l'état après chacun des pas d'une partie jouée par le joueur simulé.</summary>
        private static ulong[] Trace(string room, ulong seed, FakeBackendMode mode, double seconds)
        {
            return Trace(room, seed, mode, seconds, 1f, 0, out _);
        }

        /// <summary>Même chose, pour un joueur plus ou moins adroit et un profil donné ; rend aussi le nombre de morts.</summary>
        private static ulong[] Trace(string room, ulong seed, FakeBackendMode mode, double seconds, float aimErrorDegrees, long totalXp, out int deaths)
        {
            var world = new SimWorld(Room(room), seed, mode, options: new GameSimulationOptions { TotalXp = totalXp });
            world.PlayerOptions = new SimulatedPlayerOptions { AimErrorDegrees = aimErrorDegrees };
            var trace = new ulong[SimWorld.Steps(seconds)];
            for (int i = 0; i < trace.Length; i++)
            {
                world.Play();
                trace[i] = world.Sim.ComputeFingerprint();
            }

            deaths = world.Count(GameEventKind.PlayerDied);
            return trace;
        }

        private static int FirstDifference(ulong[] a, ulong[] b)
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] != b[i])
                {
                    return i;
                }
            }

            return a.Length == b.Length ? -1 : Math.Min(a.Length, b.Length);
        }

        [Theory]
        [InlineData("salon", FakeBackendMode.Online)]
        [InlineData("salon", FakeBackendMode.Offline)]
        [InlineData("couloir", FakeBackendMode.Online)]
        [InlineData("couloir", FakeBackendMode.Offline)]
        [InlineData("rue", FakeBackendMode.Online)]
        [InlineData("rue", FakeBackendMode.Offline)]
        public void A_simulated_player_finishes_an_encounter(string room, FakeBackendMode mode)
        {
            var world = new SimWorld(Room(room), seed: 1, mode);
            EncounterSummary? summary = null;
            world.AfterStep = () => summary ??= world.Sim.Events.Any(e => e.Kind == GameEventKind.GroupEnded && e.Flag) ? world.Sim.LastSummary : null;

            Assert.True(world.PlayUntil(() => summary != null, 120), "aucun groupe détruit en 2 minutes");

            // Tous les robots placés sont détruits, et le résumé le dit.
            GameEvent started = world.Of(GameEventKind.GroupStarted).Last();
            GameEvent ended = world.Of(GameEventKind.GroupEnded).Last();
            int destroyed = world.Log.Count(e => e.Kind == GameEventKind.RobotDestroyed && e.Step >= started.Step);
            Assert.True(started.Amount > 0);
            Assert.Equal(started.Amount, destroyed);
            Assert.Equal(started.Amount, ended.Amount);
            Assert.All(world.Sim.Robots, robot => Assert.Equal(RobotState.Destroyed, robot.State));
            Assert.Equal(GameState.Combat, world.Sim.State);
            Assert.Equal(EncounterPhase.Intermission, world.Sim.EncounterPhase);
            Assert.Equal(0, world.Count(GameEventKind.PlayerDied));

            Assert.Equal(destroyed, summary!.Kills.Count);
            Assert.Equal(destroyed, summary.Kills.Select(kill => kill.RobotId).Distinct().Count());
            Assert.True(summary.ShotsFired >= destroyed);
            Assert.True(summary.DurationMs > 0);
            Assert.All(summary.Kills, kill => Assert.InRange(kill.AtMs, 1, summary.DurationMs));
            Assert.False(summary.Died);
            Assert.True(world.Sim.StreakScore > 0);

            world.Play();
            if (mode == FakeBackendMode.Online)
            {
                // Le serveur a reçu ce résumé, l'a jugé vraisemblable et a crédité les mêmes points.
                Assert.Same(summary, Assert.Single(world.Backend.Summaries));
                Assert.Equal(0, world.Backend.Rejections);
                Assert.True(Assert.Single(world.Of(GameEventKind.RewardReceived)).Flag);
                Assert.Equal(world.Sim.StreakScore, world.Sim.TotalXp);
                Assert.Equal(world.Backend.TotalXp, world.Sim.TotalXp);
            }
            else
            {
                Assert.Equal(0, world.Backend.CompleteCalls);
                Assert.Equal(0, world.Sim.TotalXp);
                Assert.Equal(1, world.Count(GameEventKind.PlayingOffline));
            }
        }

        [Theory]
        [InlineData("salon", FakeBackendMode.Online)]
        [InlineData("couloir", FakeBackendMode.Offline)]
        [InlineData("rue", FakeBackendMode.Online)]
        public void Same_seed_and_same_inputs_give_the_same_state_at_every_step_for_5_minutes(string room, FakeBackendMode mode)
        {
            ulong[] first = Trace(room, 7, mode, 300);
            ulong[] second = Trace(room, 7, mode, 300);

            Assert.Equal(9000, first.Length);
            Assert.Equal(-1, FirstDifference(first, second));

            // L'état change bien d'un pas à l'autre : l'empreinte n'est pas une constante.
            Assert.True(first.Distinct().Count() > 8000);
        }

        [Fact]
        public void A_different_seed_gives_a_different_game()
        {
            ulong[] first = Trace("rue", 7, FakeBackendMode.Online, 30);
            ulong[] second = Trace("rue", 8, FakeBackendMode.Online, 30);

            // Les 3 s de scan sont identiques ; le premier groupe ne l'est plus.
            Assert.InRange(FirstDifference(first, second), 89, 92);
            Assert.NotEqual(first[^1], second[^1]);
        }

        // Des graines différentes donnent des parties différentes, dans chaque pièce, en ligne et hors ligne.
        [Theory]
        [InlineData("salon", 1ul, 2ul, FakeBackendMode.Online)]
        [InlineData("salon", 11ul, 12ul, FakeBackendMode.Offline)]
        [InlineData("couloir", 3ul, 4ul, FakeBackendMode.Online)]
        [InlineData("couloir", 13ul, 14ul, FakeBackendMode.Offline)]
        [InlineData("rue", 5ul, 6ul, FakeBackendMode.Offline)]
        [InlineData("rue", 1000ul, 1001ul, FakeBackendMode.Online)]
        public void Two_different_seeds_never_give_the_same_trace(string room, ulong seedA, ulong seedB, FakeBackendMode mode)
        {
            ulong[] first = Trace(room, seedA, mode, 60);
            ulong[] second = Trace(room, seedB, mode, 60);

            // Identiques pendant les 3 s de scan (89 pas), différentes dès le premier groupe et jusqu'au bout.
            Assert.InRange(FirstDifference(first, second), 89, 92);
            Assert.NotEqual(first[^1], second[^1]);
            Assert.True(first.Skip(92).Zip(second.Skip(92), (a, b) => a != b).Count(different => different) > 1700);
        }

        // Régression : parties de référence où le joueur meurt (salon en ligne au niveau 10, couloir hors
        // ligne), pour que la mort, la récupération et le nouveau scan soient dans l'empreinte figée.
        [Theory]
        [InlineData("salon", 6ul, FakeBackendMode.Online, 13500L, 0x65088169D030E22EUL)]
        [InlineData("couloir", 4ul, FakeBackendMode.Offline, 0L, 0xB77D4845C8FBECC3UL)]
        public void Final_fingerprint_of_two_reference_games_with_a_death_is_frozen(string room, ulong seed, FakeBackendMode mode, long totalXp, ulong expected)
        {
            ulong[] trace = Trace(room, seed, mode, 300, 8f, totalXp, out int deaths);

            Assert.True(deaths >= 1, "partie de référence sans mort");
            Assert.Equal($"{expected:X16}", $"{trace[^1]:X16}");
        }

        // Régression : empreinte finale de trois parties de 5 minutes, figée. Un changement de règle, de
        // réglage dans balance/ ou d'ordre des tirages la modifie ; elle se recalcule en lançant ce test.
        [Theory]
        [InlineData("salon", 1ul, FakeBackendMode.Online, 0xAC7A39A5CDDAA151UL)]
        [InlineData("couloir", 2ul, FakeBackendMode.Offline, 0x660BF8D3570FD66CUL)]
        [InlineData("rue", 3ul, FakeBackendMode.Online, 0xFD36D42EB66D712BUL)]
        public void Final_fingerprint_of_three_reference_games_is_frozen(string room, ulong seed, FakeBackendMode mode, ulong expected)
        {
            ulong[] trace = Trace(room, seed, mode, 300);

            Assert.Equal($"{expected:X16}", $"{trace[^1]:X16}");
        }

        [Theory]
        [InlineData(0.016, 0.016, 0.016)]
        [InlineData(0.033, 0.033, 0.033)]
        [InlineData(0.050, 0.050, 0.050)]
        [InlineData(0.016, 0.033, 0.050)]
        [InlineData(0.007, 0.090, 0.021)]
        public void Advance_with_irregular_frames_gives_the_same_trace_as_step(double frameA, double frameB, double frameC)
        {
            double[] frames = { frameA, frameB, frameC, frameA, frameA, frameC };
            var live = new SimWorld(FakeWorldGeometry.Street(), seed: 5);
            var inputs = new List<PlayerInput>();
            var poses = new List<(Vector3 Position, Quaternion Rotation, Vector3 Velocity)>();
            var liveTrace = new List<(int Steps, ulong Fingerprint)>();
            PlayerInput latched = default;
            double elapsed = 0;

            // Partie « en direct » : une image de durée variable par appel, entrée lue une fois par image.
            for (int frame = 0; elapsed < 60; frame++)
            {
                PlayerInput input = live.Player.Next();
                int steps = live.Sim.Advance(frames[frame % frames.Length], input);
                elapsed += frames[frame % frames.Length];
                live.Sim.ClearEvents();

                // Règle documentée : les fronts valent pour le premier pas de l'image, et attendent s'il n'y en a pas.
                PlayerInput merged = input.WithEdgesOf(latched);
                for (int i = 0; i < steps; i++)
                {
                    inputs.Add(i == 0 ? merged : merged.WithoutEdges());
                    poses.Add((live.Pose.Position, live.Pose.Rotation, live.Pose.Velocity));
                }

                latched = steps == 0 ? merged : default;
                if (steps > 0)
                {
                    liveTrace.Add((inputs.Count, live.Sim.ComputeFingerprint()));
                }
            }

            // Même partie rejouée pas à pas, avec la pose et l'entrée de chaque pas.
            var replay = new SimWorld(FakeWorldGeometry.Street(), seed: 5);
            var replayTrace = new Dictionary<int, ulong> { [0] = replay.Sim.ComputeFingerprint() };
            for (int i = 0; i < inputs.Count; i++)
            {
                replay.Pose.Position = poses[i].Position;
                replay.Pose.Rotation = poses[i].Rotation;
                replay.Pose.Velocity = poses[i].Velocity;
                replay.Sim.Step(inputs[i]);
                replay.Sim.ClearEvents();
                replayTrace[i + 1] = replay.Sim.ComputeFingerprint();
            }

            Assert.InRange(inputs.Count, 1795, 1805);
            Assert.Equal((uint)inputs.Count, live.Sim.StepCount);
            Assert.True(live.Sim.Robots.Count > 0 || live.Sim.StreakKills > 0, "la partie n'a pas atteint le combat");
            Assert.All(liveTrace, point => Assert.Equal(replayTrace[point.Steps], point.Fingerprint));
        }
    }
}
