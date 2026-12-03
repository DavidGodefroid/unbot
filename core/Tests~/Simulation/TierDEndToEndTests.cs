using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Niveau D de bout en bout (ADR 0016) : un joueur immobile, qui ne fait que tourner et tirer,
    /// termine une rencontre sur un terrain plat sans obstacle ; même graine, même résultat.</summary>
    public class TierDEndToEndTests
    {
        private const double MaxSeconds = 240;

        private sealed class Run
        {
            public List<ulong> Trace { get; } = new List<ulong>();

            public EncounterSummary? Summary { get; set; }

            public SimWorld World { get; set; } = null!;
        }

        private static Run Play(ulong seed, FakeBackendMode mode)
        {
            var start = new Vector3(0f, TierDTests.TierD.EyeHeightMeters, 0f);
            SimWorld world = TierDTests.World(DeviceTier.D, FakeWorldGeometry.OpenField(), mode: mode);
            world.Teleport(start.X, start.Z, start.Y);
            var player = new TurretPlayer(world.Sim, world.Pose, seed + 3000, aimErrorDegrees: 1f);
            var run = new Run { World = world };
            world.AfterStep = () =>
                run.Summary ??= world.Sim.Events.Any(e => e.Kind == GameEventKind.GroupEnded && e.Flag) ? world.Sim.LastSummary : null;
            for (int i = SimWorld.Steps(MaxSeconds); i > 0 && run.Summary == null; i--)
            {
                world.Step(player.Next());
                run.Trace.Add(world.Sim.ComputeFingerprint());
                Assert.Equal(start, world.Pose.Position);
            }

            return run;
        }

        [Theory]
        [InlineData(1UL, FakeBackendMode.Online)]
        [InlineData(2UL, FakeBackendMode.Online)]
        [InlineData(1UL, FakeBackendMode.Offline)]
        public void A_stationary_player_who_only_turns_and_shoots_finishes_an_encounter(ulong seed, FakeBackendMode mode)
        {
            Run run = Play(seed, mode);

            Assert.True(run.Summary != null, $"aucun groupe détruit en {MaxSeconds} s");
            SimWorld world = run.World;
            GameEvent started = world.Of(GameEventKind.GroupStarted).Last();
            int destroyed = world.Log.Count(e => e.Kind == GameEventKind.RobotDestroyed && e.Step >= started.Step);
            Assert.InRange(started.Amount, 4, 6);
            Assert.Equal(started.Amount, destroyed);
            Assert.All(world.Of(GameEventKind.RobotShot), shot => Assert.NotEqual((int)RobotShotOutcome.Blocked, shot.Detail));
            if (mode == FakeBackendMode.Online)
            {
                Assert.All(world.Backend.Requests, request => Assert.Equal(DeviceTier.D, request.DeviceTier));
            }
        }

        [Fact]
        public void Same_seed_same_result_step_by_step()
        {
            Run first = Play(7, FakeBackendMode.Online);
            Run second = Play(7, FakeBackendMode.Online);

            Assert.NotNull(first.Summary);
            Assert.Equal(first.Trace, second.Trace);
            Assert.Equal(first.World.Log.Count, second.World.Log.Count);
            Assert.Equal(first.Summary!.Kills.Select(k => (k.RobotId, k.AtMs)), second.Summary!.Kills.Select(k => (k.RobotId, k.AtMs)));
            Assert.Equal(first.Summary.DamageTaken, second.Summary.DamageTaken);
        }
    }
}
