using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// ADR 0006, conséquences : les récompenses sont appliquées dans l'ordre de leurs rencontres. Une
    /// récompense plus ancienne qu'une déjà appliquée ne fait jamais reculer l'état confirmé ni
    /// recompter une prédiction. Défaut corrigé (salon, graine 911, délai de garde 60 s) : la
    /// récompense n° 2 puis la n° 1 comptaient l'expérience deux fois puis la ramenaient en arrière
    /// (976 en local contre 1 051 au serveur en fin de partie).
    /// </summary>
    public class RewardOrderTests
    {
        /// <summary>Le serveur simulé juge chaque résumé à sa réception, dans l'ordre d'envoi ; les
        /// réponses sont retenues et rendues quand le test le décide.</summary>
        private sealed class HeldRewards
        {
            public List<(TaskCompletionSource<BackendResult<EncounterReward>> Source, BackendResult<EncounterReward> Result)> Held { get; } =
                new List<(TaskCompletionSource<BackendResult<EncounterReward>>, BackendResult<EncounterReward>)>();

            public SimWorld World { get; private set; } = null!;

            public static HeldRewards Create(ulong seed)
            {
                var held = new HeldRewards();
                var stub = new StubBackend
                {
                    OnRequest = request => held.World.Backend.RequestEncounterAsync(request, CancellationToken.None),
                    OnComplete = summary =>
                    {
                        BackendResult<EncounterReward> result = held.World.Backend.CompleteEncounterAsync(summary, CancellationToken.None).Result;
                        var source = new TaskCompletionSource<BackendResult<EncounterReward>>();
                        held.Held.Add((source, result));
                        return source.Task;
                    },
                };
                var options = new GameSimulationOptions { BackendTimeoutSeconds = 60 };
                held.World = new SimWorld(FakeWorldGeometry.LivingRoom(), seed, options: options, backend: stub);
                return held;
            }

            public void Release(int index)
            {
                (TaskCompletionSource<BackendResult<EncounterReward>> source, BackendResult<EncounterReward> result) = Held[index];
                source.SetResult(result);
            }
        }

        private static int Rewards(SimWorld world) => world.Of(GameEventKind.RewardReceived).Count(e => e.Flag);

        [Fact]
        public void An_older_reward_received_after_a_newer_one_neither_counts_twice_nor_goes_back()
        {
            HeldRewards held = HeldRewards.Create(911);
            SimWorld world = held.World;
            Assert.True(world.PlayUntil(() => held.Held.Count == 2, 600), "moins de deux groupes en 10 minutes");
            long server = world.Backend.TotalXp;
            Assert.True(server > 0);
            Assert.Equal(server, world.Sim.TotalXp);

            // N° 2 d'abord : son total comprend la n° 1, dont la prédiction ne compte plus.
            held.Release(1);
            world.Step();
            Assert.Equal(1, Rewards(world));
            Assert.Equal(server, world.Sim.ConfirmedXp);
            Assert.Equal(server, world.Sim.TotalXp);
            Assert.Equal(world.Backend.StreakScore, world.Sim.RecordedStreakScore);
            EncounterReward newest = world.Sim.LastReward!;

            // Puis la n° 1, plus ancienne : rien ne recule, rien n'est recompté.
            held.Release(0);
            world.Step();
            Assert.Equal(2, Rewards(world));
            Assert.Equal(server, world.Sim.ConfirmedXp);
            Assert.Equal(server, world.Sim.TotalXp);
            Assert.Equal(world.Backend.Level, world.Sim.Level);
            Assert.Equal(world.Backend.StreakScore, world.Sim.RecordedStreakScore);
            Assert.Equal(world.Backend.StreakKills, world.Sim.StreakKills);
            Assert.Same(newest, world.Sim.LastReward);
        }

        [Fact]
        public void A_whole_game_with_every_pair_of_rewards_inverted_ends_equal_to_the_server()
        {
            HeldRewards held = HeldRewards.Create(911);
            SimWorld world = held.World;
            int released = 0;
            long lowest = 0;
            for (int second = 0; second < 8 * 60; second++)
            {
                world.Play(GameSimulation.StepsPerSecond);
                if (held.Held.Count - released >= 2)
                {
                    held.Release(released + 1);
                    world.Step();
                    Assert.True(world.Sim.ConfirmedXp >= lowest);
                    lowest = world.Sim.ConfirmedXp;
                    held.Release(released);
                    world.Step();
                    Assert.True(world.Sim.ConfirmedXp >= lowest, "l'expérience confirmée a reculé");
                    lowest = world.Sim.ConfirmedXp;
                    released += 2;
                }
            }

            // Fin de partie entre deux groupes : toutes les réponses arrivent.
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase != EncounterPhase.Active, 120));
            for (; released < held.Held.Count; released++)
            {
                held.Release(released);
            }

            world.Step();
            Assert.True(released >= 6, "moins de six récompenses en 8 minutes");
            Assert.Equal(world.Backend.TotalXp, world.Sim.ConfirmedXp);
            Assert.Equal(world.Backend.TotalXp, world.Sim.TotalXp);
            Assert.Equal(world.Backend.Level, world.Sim.Level);
            Assert.Equal(world.Backend.StreakScore, world.Sim.RecordedStreakScore);
        }

        [Fact]
        public void An_older_refusal_after_a_newer_reward_does_not_unrecord_points_the_server_already_settled()
        {
            HeldRewards held = HeldRewards.Create(911);
            SimWorld world = held.World;
            Assert.True(world.PlayUntil(() => held.Held.Count == 2, 600));
            held.Release(1);
            world.Step();
            long recorded = world.Sim.RecordedStreakScore;
            long xp = world.Sim.TotalXp;

            // La n° 1 revient refusée, après la n° 2 : le serveur a réglé la série et l'expérience avec la n° 2.
            held.Held[0].Source.SetResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.AlreadyCompleted));
            world.Step();

            Assert.Equal(recorded, world.Sim.RecordedStreakScore);
            Assert.Equal(xp, world.Sim.TotalXp);
            Assert.Equal(BackendErrorCode.AlreadyCompleted, world.Sim.LastBackendError);
        }
    }
}
