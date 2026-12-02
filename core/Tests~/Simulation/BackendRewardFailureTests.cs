using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Suite de <see cref="BackendFailureTests"/> : résumés de rencontre dont la réponse lève, tarde ou
    /// ne vient jamais, et reproductibilité quand le serveur a de la latence.
    /// </summary>
    public class BackendRewardFailureTests
    {
        private const int TimeoutSteps = 300;

        private static BackendResult<Encounter> OneScout(int number)
        {
            return BackendResult<Encounter>.Success(StubBackend.Encounter("stub-" + number, 7, RobotType.Scout));
        }

        private static BackendResult<EncounterReward> Reward(long xpTotal)
        {
            return BackendResult<EncounterReward>.Success(new EncounterReward { Points = 10, XpTotal = xpTotal, Level = 1, StreakScore = xpTotal, Multiplier = 1f });
        }

        private static SimWorld World(StubBackend backend, GameSimulationOptions? options = null)
        {
            return new SimWorld(SimWorld.OpenRoom(), options: options, backend: backend);
        }

        /// <summary>Détruit l'Éclaireur du groupe en cours et attend le groupe suivant.</summary>
        private static void DestroyGroup(SimWorld world)
        {
            int groups = world.Count(GameEventKind.GroupStarted);
            Assert.True(world.StepUntil(() => world.Sim.Robots.Count == 1 && world.Sim.Robots[0].State != RobotState.Arriving, 5));
            Assert.True(world.Kill(world.Sim.Robots[0].Id));
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) > groups, 60));
        }

        [Fact]
        public void A_completion_that_throws_ends_the_group_once_and_the_next_group_is_asked_to_the_server_again()
        {
            var backend = new StubBackend { OnComplete = summary => throw new InvalidOperationException("panne") };
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count));
            SimWorld world = World(backend);
            world.StartFirstGroup();

            DestroyGroup(world);

            // Avant correction : l'exception sortait de Step à chaque pas et la fin du groupe était rejouée.
            Assert.Single(backend.Summaries);
            Assert.Single(world.Of(GameEventKind.GroupEnded));
            GameEvent refused = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.False(refused.Flag);
            Assert.Equal((int)BackendErrorCode.Unknown, refused.Detail);
            Assert.Equal(0, world.Sim.TotalXp);

            // Le repli ne vaut que pour cet appel : le groupe suivant vient du serveur, et il est crédité.
            Assert.Equal(2, backend.Requests.Count);
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.Equal(1, world.Sim.GroupsDestroyedInStreak);
        }

        [Fact]
        public void After_a_local_fallback_the_next_group_is_asked_to_the_server_again()
        {
            var backend = new StubBackend();
            backend.OnRequest = request => backend.Requests.Count == 1
                ? new TaskCompletionSource<BackendResult<Encounter>>().Task
                : Task.FromResult(OneScout(backend.Requests.Count));
            SimWorld world = World(backend);
            world.Step(90 + TimeoutSteps);
            Assert.False(world.Sim.IsEncounterCredited);

            Assert.True(world.StepUntil(() => world.Sim.Robots.All(robot => robot.State != RobotState.Arriving), 5));
            foreach (uint id in world.Sim.Robots.Select(robot => robot.Id).ToList())
            {
                Assert.True(world.Kill(id));
            }

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 60));
            Assert.Equal(2, backend.Requests.Count);
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.Empty(backend.Summaries);
        }

        [Fact]
        public void A_reward_that_never_comes_does_not_hold_back_the_next_ones_and_is_dropped_after_10_seconds()
        {
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count));
            backend.OnComplete = summary => backend.Summaries.Count == 1
                ? new TaskCompletionSource<BackendResult<EncounterReward>>().Task
                : Task.FromResult(Reward(100L * backend.Summaries.Count));

            // Délai de garde de 2 minutes : la première récompense est encore attendue quand la deuxième arrive.
            SimWorld world = World(backend, new GameSimulationOptions { BackendTimeoutSeconds = 120 });
            world.StartFirstGroup();
            DestroyGroup(world);
            uint firstSent = world.Of(GameEventKind.GroupEnded)[0].Step;
            Assert.Equal(0, world.Count(GameEventKind.RewardReceived));
            Assert.Equal(10, world.Sim.TotalXp);

            DestroyGroup(world);

            // Avant correction, seule la tête de file était lue : la deuxième récompense attendait sans fin.
            GameEvent second = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.True(second.Flag);
            // Son total, plus récent, comprend la première : la prédiction de celle-ci ne compte plus (ADR 0006).
            Assert.Equal(200, world.Sim.ConfirmedXp);
            Assert.Equal(200, world.Sim.TotalXp);

            // Au bout du délai, la première est abandonnée sans rien retirer de plus.
            world.StepUntil(() => world.Count(GameEventKind.RewardReceived) == 2, 125);
            GameEvent dropped = world.Of(GameEventKind.RewardReceived)[1];
            Assert.False(dropped.Flag);
            Assert.Equal((int)BackendErrorCode.Offline, dropped.Detail);
            Assert.Equal(firstSent + 3600u, dropped.Step);
            Assert.Equal(200, world.Sim.TotalXp);
        }

        [Fact]
        public void At_most_4_rewards_are_awaited_and_the_oldest_is_dropped_first()
        {
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count));
            backend.OnComplete = summary => new TaskCompletionSource<BackendResult<EncounterReward>>().Task;
            SimWorld world = World(backend, new GameSimulationOptions { BackendTimeoutSeconds = 3600 });
            world.StartFirstGroup();

            for (int group = 0; group < 4; group++)
            {
                DestroyGroup(world);
            }

            Assert.Equal(0, world.Count(GameEventKind.RewardReceived));
            long predicted = world.Sim.TotalXp;
            DestroyGroup(world);

            // Cinquième résumé envoyé : la plus ancienne attente est abandonnée. Sa prédiction (10 points)
            // reste, non confirmée, jusqu'à la prochaine récompense reçue.
            Assert.Equal(5, backend.Summaries.Count);
            GameEvent dropped = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.False(dropped.Flag);
            Assert.Equal((int)BackendErrorCode.Offline, dropped.Detail);
            Assert.Equal(world.Of(GameEventKind.GroupEnded)[4].Step, dropped.Step);
            Assert.True(world.Sim.TotalXp > predicted);
            Assert.Equal(10, world.Sim.UnconfirmedXp);
            Assert.Equal(0, world.Sim.ConfirmedXp);
        }

        [Fact]
        public void A_reward_that_arrives_during_a_pause_is_applied_at_the_resume()
        {
            var answer = new TaskCompletionSource<BackendResult<EncounterReward>>();
            var backend = new StubBackend { OnComplete = summary => answer.Task };
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count));
            SimWorld world = World(backend);
            world.StartFirstGroup();
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);
            Assert.True(world.Kill(1));
            world.Pose.IsLightSufficient = false;
            world.Step(400);
            answer.SetResult(Reward(55));
            world.Step(10);
            world.Pose.IsLightSufficient = true;
            Assert.Equal(0, world.Count(GameEventKind.RewardReceived));

            world.Step(new PlayerInput(resume: true));
            world.Step();

            Assert.True(Assert.Single(world.Of(GameEventKind.RewardReceived)).Flag);
            Assert.Equal(55, world.Sim.TotalXp);
        }

        /// <summary>Empreinte après chaque pas d'une partie de 3 minutes dans la rue, serveur simulé à latence fixe.</summary>
        private static List<ulong> Trace(int latencySteps, out int offlineGroups, out int rewards)
        {
            var world = new SimWorld(FakeWorldGeometry.Street(), seed: 9);
            world.Backend.LatencySteps = latencySteps;
            var trace = new List<ulong>();
            for (int i = 0; i < SimWorld.Steps(180); i++)
            {
                world.Play();
                trace.Add(world.Sim.ComputeFingerprint());
            }

            offlineGroups = world.Count(GameEventKind.PlayingOffline);
            rewards = world.Of(GameEventKind.RewardReceived).Count(e => e.Flag);
            return trace;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(45)]
        [InlineData(299)]
        [InlineData(400)]
        public void Same_seed_and_same_latencies_give_the_same_state_at_every_step(int latencySteps)
        {
            List<ulong> first = Trace(latencySteps, out int offlineGroups, out int rewards);
            List<ulong> second = Trace(latencySteps, out _, out _);

            Assert.Equal(first, second);

            // Sous le délai de garde tout vient du serveur ; au-delà (400 pas), tout est local et rien n'est crédité.
            Assert.Equal(latencySteps > TimeoutSteps, offlineGroups > 0);
            Assert.Equal(latencySteps > TimeoutSteps, rewards == 0);
        }

        [Fact]
        public void A_different_latency_gives_a_different_game()
        {
            Assert.NotEqual(Trace(0, out _, out _)[^1], Trace(45, out _, out _)[^1]);
        }
    }
}
