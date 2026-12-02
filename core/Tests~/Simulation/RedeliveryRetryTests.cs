using System.Linq;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// ADR 0005 : le serveur redélivre la rencontre en cours tant que son résumé ne lui est pas parvenu.
    /// Quand il rend celle que la simulation vient de terminer, dont le résumé est en route, la
    /// simulation redemande après 2 s, au plus 5 fois, au lieu de jouer en local.
    /// </summary>
    public class RedeliveryRetryTests
    {
        private static SimWorld OnlineWorld()
        {
            var world = new SimWorld(FakeWorldGeometry.LivingRoom(), 61);
            world.Backend.RedeliversOpenEncounter = true;
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active && world.Sim.IsEncounterCredited, 60));
            return world;
        }

        [Fact]
        public void A_finished_encounter_delivered_again_is_asked_for_after_a_short_delay_until_its_summary_arrives()
        {
            SimWorld world = OnlineWorld();

            // Le résumé de ce groupe reste en route.
            world.Backend.HoldsSummaries = true;
            string played = world.Backend.Delivered[^1].EncounterId;
            Assert.True(world.PlayUntil(() => world.Backend.Redeliveries == 1, 120));
            Assert.Equal(1, world.Backend.HeldSummaries);
            int offline = world.Count(GameEventKind.PlayingOffline);

            // Pas de groupe local : la simulation attend 2 s puis redemande.
            world.Play();
            Assert.Equal(EncounterPhase.Intermission, world.Sim.EncounterPhase);
            Assert.InRange(world.Sim.NextGroupSeconds, 1.9f, 2f);
            int requests = world.Backend.EncounterRequests;
            Assert.True(world.PlayUntil(() => world.Backend.EncounterRequests > requests, 3));
            Assert.Equal(2, world.Backend.Redeliveries);

            // Le résumé arrive : la demande suivante délivre une rencontre nouvelle, jouée et créditée.
            world.Backend.HoldsSummaries = false;
            int groups = world.Count(GameEventKind.GroupStarted);
            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.GroupStarted) > groups, 5));
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.NotEqual(played, world.Backend.Delivered[^1].EncounterId);
            Assert.Equal(offline, world.Count(GameEventKind.PlayingOffline));
            Assert.Equal(2, world.Backend.Redeliveries);
        }

        [Fact]
        public void The_wait_is_bounded_then_the_group_is_local_and_the_next_one_asks_the_server_again()
        {
            SimWorld world = OnlineWorld();
            world.Backend.HoldsSummaries = true;
            Assert.True(world.PlayUntil(() => world.Backend.Redeliveries == 1, 120));
            int groups = world.Count(GameEventKind.GroupStarted);

            // Cinq redemandes espacées de 2 s, puis un groupe local : 10 s au plus.
            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.GroupStarted) > groups, 10.2));
            Assert.Equal(6, world.Backend.Redeliveries);
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.Equal(BackendErrorCode.AlreadyCompleted, world.Sim.LastBackendError);

            // Ce n'est pas « local pour toute la partie » : le résumé arrivé, le groupe suivant vient du serveur.
            world.Backend.HoldsSummaries = false;
            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.GroupStarted) > groups + 1, 120));
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.Equal(6, world.Backend.Redeliveries);
        }

        [Fact]
        public void Redelivery_retries_are_technical_options()
        {
            var options = new GameSimulationOptions();
            Assert.Equal(2.0, options.RedeliveryRetrySeconds);
            Assert.Equal(5, options.RedeliveryRetries);
            Assert.Equal(10.0, options.RedeliveryRetrySeconds * options.RedeliveryRetries);
        }

        [Fact]
        public async Task Held_summaries_are_judged_in_order_once_released()
        {
            var backend = new FakeBackend(SimWorld.Config, 1) { RedeliversOpenEncounter = true, HoldsSummaries = true };
            Encounter open = (await backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 30f }, default)).Value!;
            var reward = backend.CompleteEncounterAsync(new EncounterSummary { EncounterId = open.EncounterId, DurationMs = 60000 }, default);
            backend.AdvanceStep();
            Assert.False(reward.IsCompleted);
            Assert.Empty(backend.Summaries);

            backend.HoldsSummaries = false;
            Assert.Equal(0, backend.HeldSummaries);
            backend.AdvanceStep();
            Assert.True(reward.IsCompleted);
            Assert.Single(backend.Summaries);
            Assert.Equal(open.EncounterId, backend.Summaries.Single().EncounterId);
        }
    }
}
