using System.Linq;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Le résumé d'une rencontre délivrée par le serveur est toujours remis au backend, qu'il se dise
    /// en ligne ou non : c'est lui (<c>Game.Net</c> garde une file et la rejoue) qui décide. Défaut
    /// corrigé : rencontre délivrée, coupure, fin du groupe, et aucun <c>rpc_complete_encounter</c>
    /// (6 groupes crédités joués, 5 réglés).
    /// </summary>
    public class SummaryDeliveryTests
    {
        private static BackendResult<Encounter> OneScout(string id)
        {
            return BackendResult<Encounter>.Success(StubBackend.Encounter(id, 7, RobotType.Scout));
        }

        /// <summary>Détruit les robots du groupe en cours, un par un.</summary>
        private static void DestroyGroup(SimWorld world)
        {
            Assert.True(world.StepUntil(() => world.Sim.Robots.Count > 0 && world.Sim.Robots.All(robot => robot.State != RobotState.Arriving), 5));
            foreach (uint id in world.Sim.Robots.Select(robot => robot.Id).ToList())
            {
                Assert.True(world.Kill(id));
            }
        }

        private static SimWorld OneScoutPerGroup(bool replaysSummaries)
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.ReplaysSummaries = replaysSummaries;
            for (int group = 0; group < 4; group++)
            {
                world.Backend.QueueEncounter(new[] { RobotType.Scout });
            }

            world.StartFirstGroup();
            return world;
        }

        [Fact]
        public void A_credited_encounter_always_hands_its_summary_to_the_backend_even_offline()
        {
            SimWorld world = OneScoutPerGroup(replaysSummaries: true);
            Assert.True(world.Sim.IsEncounterCredited);

            // Coupure après la délivrance : le backend se dit hors ligne quand le groupe finit.
            world.Backend.Mode = FakeBackendMode.Offline;
            DestroyGroup(world);

            Assert.Equal(1, world.Backend.CompleteCalls);
            Assert.Equal(1, world.Backend.QueuedSummaries);
            Assert.Equal("fake-1", world.Sim.LastSummary!.EncounterId);
            Assert.Single(world.Sim.LastSummary.Kills);
            Assert.False(world.Sim.LastSummary.Died);

            // La prédiction locale reste, marquée non confirmée.
            world.Step();
            GameEvent answer = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.False(answer.Flag);
            Assert.Equal((int)BackendErrorCode.Offline, answer.Detail);
            Assert.Equal(10, world.Sim.TotalXp);
            Assert.Equal(10, world.Sim.UnconfirmedXp);
            Assert.Equal(0, world.Sim.ConfirmedXp);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);

            // Non confirmée, elle ne fait pas un record (#328).
            Assert.Equal(0, world.Sim.ConfirmedStreakScore);
            Assert.Equal(0, world.Sim.BestStreakScore);
        }

        [Fact]
        public void Back_online_a_backend_that_replays_its_queue_confirms_everything()
        {
            SimWorld world = OneScoutPerGroup(replaysSummaries: true);
            world.Backend.Mode = FakeBackendMode.Offline;
            DestroyGroup(world);

            // Retour en ligne : la demande du groupe suivant rejoue la file, puis ce groupe est réglé à son tour.
            world.Backend.Mode = FakeBackendMode.Online;
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            Assert.Equal(0, world.Backend.QueuedSummaries);
            Assert.True(world.Sim.IsEncounterCredited);
            DestroyGroup(world);
            world.Step();

            // Deux Éclaireurs, 10 puis 11 points : le serveur a tout reçu, dans l'ordre, et son total fait foi.
            Assert.Equal("fake-1, fake-2", string.Join(", ", world.Backend.Summaries.Select(summary => summary.EncounterId)));
            Assert.Equal(21, world.Backend.TotalXp);
            Assert.Equal(21, world.Sim.TotalXp);
            Assert.Equal(21, world.Sim.ConfirmedXp);
            Assert.Equal(0, world.Sim.UnconfirmedXp);
            Assert.Equal(21, world.Sim.StreakScore);
            Assert.Equal(21, world.Sim.RecordedStreakScore);
            Assert.Equal(1.2f, world.Sim.Multiplier);
        }

        [Fact]
        public void Back_online_a_backend_that_lost_the_summary_makes_the_server_total_win()
        {
            SimWorld world = OneScoutPerGroup(replaysSummaries: false);
            world.Backend.Mode = FakeBackendMode.Offline;
            DestroyGroup(world);
            world.Backend.Mode = FakeBackendMode.Online;
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            DestroyGroup(world);
            Assert.Equal(21, world.Sim.TotalXp);
            world.Step();

            // Le serveur n'a vu que la deuxième rencontre : 10 points, multiplicateur ×1,1. La prédiction
            // non confirmée de la première est retirée, le score de série et le multiplicateur suivent.
            Assert.Equal("fake-2", Assert.Single(world.Backend.Summaries).EncounterId);
            Assert.Equal(10, world.Sim.TotalXp);
            Assert.Equal(10, world.Sim.ConfirmedXp);
            Assert.Equal(0, world.Sim.UnconfirmedXp);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(1.1f, world.Sim.Multiplier);
        }

        [Fact]
        public void A_locally_generated_encounter_sends_nothing_even_when_the_backend_comes_back()
        {
            var world = new SimWorld(SimWorld.OpenRoom(), mode: FakeBackendMode.Offline);
            world.Backend.ReplaysSummaries = true;
            world.StartFirstGroup();
            world.Backend.Mode = FakeBackendMode.Online;

            DestroyGroup(world);

            Assert.Equal(0, world.Backend.CompleteCalls);
            Assert.Equal(0, world.Sim.UnconfirmedXp);
            Assert.Equal(0, world.Sim.TotalXp);
        }

        [Fact]
        public void More_than_8_unconfirmed_encounters_drop_the_oldest_prediction()
        {
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline)),
            };
            backend.OnRequest = request => Task.FromResult(OneScout("stub-" + backend.Requests.Count));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend);
            world.StartFirstGroup();
            for (int group = 1; group <= 9; group++)
            {
                DestroyGroup(world);
                Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == group + 1, 45));
            }

            // Neuf résumés remis, huit prédictions gardées : la première (10 points) est abandonnée.
            Assert.Equal(9, backend.Summaries.Count);
            long predicted = world.Of(GameEventKind.RobotDestroyed).Sum(e => (long)e.Amount);
            Assert.Equal(predicted - 10, world.Sim.UnconfirmedXp);
            Assert.Equal(predicted - 10, world.Sim.TotalXp);
            Assert.Equal(predicted - 10, world.Sim.RecordedStreakScore);
        }

        [Fact]
        public void An_encounter_delivered_again_after_it_was_finished_is_asked_for_again_at_most_5_times_then_played_locally()
        {
            // ADR 0005 : rpc_request_encounter redélivre la rencontre en cours tant que son résumé n'est pas reçu.
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline)),
            };
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count == 3 ? "b" : "a"));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend);
            world.StartFirstGroup();
            DestroyGroup(world);

            // Deuxième demande : encore « a », déjà jouée ; redemande 2 s plus tard. Troisième : « b », jouée et créditée.
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            Assert.Equal(3, backend.Requests.Count);
            Assert.True(world.Sim.IsEncounterCredited);
            DestroyGroup(world);
            Assert.Equal("b", world.Sim.LastSummary!.EncounterId);

            // Ensuite le serveur ne rend plus que « a », différente de celle qui vient de finir : elle est jouée.
            // Puis « a » après l'avoir finie, et encore aux 5 redemandes (une toutes les 2 s) : le groupe est local.
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 3, 45));
            Assert.True(world.Sim.IsEncounterCredited);
            DestroyGroup(world);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 4, 45));
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.Equal(BackendErrorCode.AlreadyCompleted, world.Sim.LastBackendError);
            Assert.Equal(10, backend.Requests.Count);
        }
    }
}
