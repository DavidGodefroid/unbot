using System.Linq;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// ADR 0006. Section 2 : « Mort en solo : la série retombe à zéro ». Une mort dans un groupe généré
    /// hors connexion n'atteint pas le serveur ; au retour, la série locale ne reprend jamais la part de
    /// série serveur antérieure à cette mort, et la demande suivante la déclare (<c>StreakEnded</c>).
    /// Défaut corrigé (salon, graine 61) : 168 points crédités, coupure, mort dans un groupe local,
    /// retour ; à la première récompense la série valait 185 points, 8 robots, ×1,8, meilleur score
    /// 185, pour 10 points marqués depuis la mort.
    /// </summary>
    public class OfflineDeathTests
    {
        private static readonly RobotType[] OneScout = { RobotType.Scout };

        private static FakeWorldGeometry Room(ulong seed)
        {
            return seed % 3 == 1 ? FakeWorldGeometry.LivingRoom()
                : seed % 3 == 2 ? FakeWorldGeometry.Corridor()
                : FakeWorldGeometry.Street();
        }

        private static int Rewards(SimWorld world) => world.Of(GameEventKind.RewardReceived).Count(e => e.Flag);

        /// <summary>Joue en ligne jusqu'à une série créditée et confirmée d'au moins 7 robots (×1,7), entre deux
        /// groupes. Le serveur simulé redélivre (ADR 0005) et rejoue les résumés gardés, comme <c>Game.Net</c>.</summary>
        private static SimWorld OnlineStreak(ulong seed)
        {
            var world = new SimWorld(Room(seed), seed);
            world.Backend.RedeliversOpenEncounter = true;
            world.Backend.ReplaysSummaries = true;
            Assert.True(
                world.PlayUntil(
                    () => world.Sim.EncounterPhase == EncounterPhase.Intermission && world.Sim.StreakKills >= 7
                        && world.Backend.StreakKills == world.Sim.StreakKills && world.Backend.StreakScore == world.Sim.RecordedStreakScore,
                    900),
                "pas de série créditée de 7 robots en 15 minutes");
            Assert.True(world.Sim.StreakScore >= 140);
            Assert.True(world.Sim.Multiplier >= 1.7f);
            Assert.False(world.Sim.StreakEndUndeclared);
            return world;
        }

        /// <summary>Le prochain groupe est un Éclaireur délivré par le serveur ; rend la main quand il est là.</summary>
        private static void StartScoutFromServer(SimWorld world)
        {
            int groups = world.Count(GameEventKind.GroupStarted);
            world.Backend.QueueEncounter(OneScout);
            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.GroupStarted) > groups, 120));
            Assert.True(world.Sim.IsEncounterCredited);
        }

        /// <summary>Coupure, puis mort dans un groupe local : le joueur ne se défend plus.</summary>
        private static void DieOffline(SimWorld world)
        {
            int deaths = world.Count(GameEventKind.PlayerDied);
            world.Backend.Mode = FakeBackendMode.Offline;
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active && !world.Sim.IsEncounterCredited, 120));
            Assert.Equal(deaths, world.Count(GameEventKind.PlayerDied));
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) > deaths, 300), "le joueur immobile a survécu 5 minutes");
            Assert.True(world.Sim.StreakEndUndeclared);
            Assert.Equal(0, world.Sim.StreakScore);
        }

        /// <summary>Retour en ligne : un Éclaireur du serveur, détruit, puis sa récompense.</summary>
        private static void ComeBackAndScoreOneScout(SimWorld world)
        {
            int rewards = Rewards(world);
            world.Backend.Mode = FakeBackendMode.Online;
            StartScoutFromServer(world);
            Assert.True(world.PlayUntil(() => Rewards(world) > rewards, 60));
        }

        /// <summary>Une fois réconcilié, l'état local est celui du serveur.</summary>
        private static void AssertSameAsServer(SimWorld world)
        {
            Assert.Equal(world.Backend.StreakScore, world.Sim.RecordedStreakScore);
            Assert.Equal(world.Backend.StreakKills, world.Sim.StreakKills);
            Assert.Equal(world.Backend.Multiplier, world.Sim.Multiplier);
            // Le meilleur score confirmé ne compte que les réponses reçues : un résumé rejoué par le
            // backend, dont la réponse n'est jamais revenue, reste dans la seule prédiction (#328).
            Assert.Equal(world.Backend.BestStreakScore, world.Sim.PredictedBestStreakScore);
            Assert.True(world.Sim.BestStreakScore <= world.Backend.BestStreakScore);
            Assert.Equal(world.Backend.TotalXp, world.Sim.TotalXp);
            Assert.Equal(world.Backend.TotalXp, world.Sim.ConfirmedXp);
            Assert.Equal(world.Backend.Level, world.Sim.Level);
            Assert.Equal(0, world.Sim.UnconfirmedXp);
        }

        [Theory]
        [InlineData(61ul)]
        [InlineData(62ul)]
        [InlineData(63ul)]
        public void A_death_in_a_local_group_ends_the_streak_for_good_and_is_declared_at_the_next_request(ulong seed)
        {
            SimWorld world = OnlineStreak(seed);
            long best = world.Sim.PredictedBestStreakScore;
            int declared = world.Backend.Requests.Count(request => request.StreakEnded);

            DieOffline(world);
            ComeBackAndScoreOneScout(world);

            // Un Éclaireur depuis la mort : 10 points, un robot, ×1,1. Rien de la série d'avant.
            Assert.Equal(10, world.Sim.StreakScore);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(1, world.Sim.StreakKills);
            Assert.Equal(1.1f, world.Sim.Multiplier);
            Assert.Equal(best, world.Sim.BestStreakScore);

            // La demande a déclaré la fin de série, une fois ; le serveur est reparti en vague 1.
            Assert.Equal(0, declared);
            Assert.True(world.Backend.Requests[^1].StreakEnded);
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
            Assert.Equal(1, world.Backend.Delivered[^1].Wave);
            Assert.False(world.Sim.StreakEndUndeclared);
            AssertSameAsServer(world);

            // La demande suivante ne déclare plus rien.
            int requests = world.Backend.Requests.Count;
            Assert.True(world.PlayUntil(() => world.Backend.Requests.Count > requests, 60));
            Assert.False(world.Backend.Requests[^1].StreakEnded);
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
        }

        [Theory]
        [InlineData(61ul)]
        [InlineData(62ul)]
        [InlineData(63ul)]
        public void Even_if_the_server_keeps_its_streak_open_the_local_streak_never_takes_back_what_came_before_the_death(ulong seed)
        {
            // Serveur d'avant l'ADR 0006 : il ne lit pas StreakEnded et sa série continue.
            SimWorld world = OnlineStreak(seed);
            world.Backend.IgnoresStreakEnded = true;
            long best = world.Sim.PredictedBestStreakScore;
            long serverBefore = world.Backend.StreakScore;

            DieOffline(world);
            ComeBackAndScoreOneScout(world);

            // La récompense porte toute la série du serveur ; la série locale n'en reprend rien.
            Assert.True(world.Sim.LastReward!.StreakScore > serverBefore + 10);
            Assert.True(world.Sim.LastReward.Multiplier >= 1.6f);
            Assert.Equal(10, world.Sim.StreakScore);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(1, world.Sim.StreakKills);
            Assert.Equal(1.1f, world.Sim.Multiplier);
            Assert.Equal(best, world.Sim.BestStreakScore);

            // Mort en ligne ensuite : le score de la série close reste celui marqué depuis la mort précédente.
            world.Backend.QueueEncounter(new[] { RobotType.Brute, RobotType.Brute, RobotType.Brute });
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active, 60));
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 2, 300));
            world.Step(2);
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(best, world.Sim.BestStreakScore);
        }

        [Fact]
        public void After_a_death_offline_and_several_local_groups_only_the_credited_part_is_recorded()
        {
            SimWorld world = OnlineStreak(61);
            long best = world.Sim.PredictedBestStreakScore;
            DieOffline(world);

            // Toujours hors connexion : récupération, scan, puis des groupes locaux, sans mourir.
            int deaths = world.Count(GameEventKind.PlayerDied);
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Intermission && world.Sim.StreakKills >= 6, 900));
            Assert.Equal(deaths, world.Count(GameEventKind.PlayerDied));
            Assert.True(world.Count(GameEventKind.GroupEnded) - world.Backend.Delivered.Count >= 3, "moins de deux groupes locaux depuis la mort");
            long shown = world.Sim.StreakScore;
            Assert.True(shown >= 75);
            Assert.Equal(0, world.Sim.RecordedStreakScore);
            Assert.True(world.Sim.StreakEndUndeclared);

            ComeBackAndScoreOneScout(world);

            // Le serveur a compté l'Éclaireur à ×1,0 dans une série neuve : 10 points enregistrés. Les
            // points des groupes locaux restent affichés, sans compter dans le multiplicateur.
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(shown + 10, world.Sim.StreakScore);
            Assert.Equal(best, world.Sim.BestStreakScore);
            AssertSameAsServer(world);
        }

        [Fact]
        public void A_death_offline_while_an_earlier_completion_is_unconfirmed_keeps_that_completion_in_the_ended_streak()
        {
            SimWorld world = OnlineStreak(61);
            long before = world.Sim.RecordedStreakScore;

            // Un Éclaireur délivré, puis la coupure : son résumé est gardé par le backend, non confirmé.
            StartScoutFromServer(world);
            world.Backend.Mode = FakeBackendMode.Offline;
            Assert.True(world.PlayUntil(() => world.Sim.UnconfirmedXp > 0, 60));
            long scout = world.Sim.RecordedStreakScore - before;
            Assert.Equal(scout, world.Sim.UnconfirmedXp);
            Assert.Equal(1, world.Backend.QueuedSummaries);

            DieOffline(world);
            Assert.Equal(before + scout, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(before, world.Sim.LastStreakRecordedScore);
            ComeBackAndScoreOneScout(world);

            // Le résumé gardé a été rejoué avant la demande : il compte dans la série close, pas dans la nouvelle.
            Assert.Equal(0, world.Backend.QueuedSummaries);
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
            // Sa réponse n'est jamais revenue au client : la part confirmée de la série close s'arrête
            // avant lui, la prédiction le compte (#328).
            Assert.Equal(before + scout, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(before, world.Sim.LastStreakRecordedScore);
            Assert.Equal(10, world.Sim.StreakScore);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.True(world.Sim.PredictedBestStreakScore >= before + scout);
            AssertSameAsServer(world);
        }

        [Fact]
        public void A_redelivered_encounter_answers_the_declaration_and_ends_the_streak()
        {
            SimWorld world = OnlineStreak(61);

            // Le résumé de cet Éclaireur est perdu (backend sans rejeu) : pour le serveur, sa rencontre reste en cours.
            world.Backend.ReplaysSummaries = false;
            StartScoutFromServer(world);
            string lost = world.Backend.Delivered[^1].EncounterId;
            world.Backend.Mode = FakeBackendMode.Offline;
            Assert.True(world.PlayUntil(() => world.Sim.UnconfirmedXp > 0, 60));
            DieOffline(world);

            // Retour : la demande porte StreakEnded ; le serveur termine la série et redélivre la
            // rencontre déjà jouée (ADR 0007, point 1). La déclaration est acquise (point 2).
            world.Backend.Mode = FakeBackendMode.Online;
            int requests = world.Backend.Requests.Count;
            Assert.True(world.PlayUntil(() => world.Backend.Redeliveries >= 1, 120));
            Assert.True(world.Backend.Requests[requests].StreakEnded);
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
            Assert.Equal(0, world.Backend.StreakScore);
            world.Step();
            Assert.False(world.Sim.StreakEndUndeclared);

            // La rencontre redélivrée est celle déjà terminée : redemandée sans rien déclarer, puis jouée en local.
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active, 120));
            Assert.Equal(lost, world.Backend.Delivered[^1].EncounterId);
            Assert.All(world.Backend.Requests.Skip(requests + 1), request => Assert.False(request.StreakEnded));
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
        }

        [Fact]
        public void A_late_encounter_delivered_again_after_a_death_offline_counts_in_the_new_streak()
        {
            SimWorld world = OnlineStreak(61);
            long serverBest = world.Backend.BestStreakScore;

            // Le serveur ouvre la rencontre suivante mais répond après le délai de garde (10 s) : groupe local.
            world.Backend.LatencySteps = 20 * GameSimulation.StepsPerSecond;
            int delivered = world.Backend.Delivered.Count;
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active && !world.Sim.IsEncounterCredited, 120));
            Assert.Equal(delivered + 1, world.Backend.Delivered.Count);
            string late = world.Backend.Delivered[^1].EncounterId;
            DieOffline(world);

            // Retour : la demande déclare la fin de série ; le serveur la termine, puis redélivre la rencontre ouverte.
            world.Backend.LatencySteps = 0;
            world.Backend.Mode = FakeBackendMode.Online;
            Assert.True(world.PlayUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active, 120));
            Assert.Equal(late, world.Backend.Delivered[^1].EncounterId);
            Assert.True(world.Backend.Requests[^1].StreakEnded);
            Assert.True(world.Backend.Redeliveries >= 1);
            Assert.Equal(1, world.Backend.StreakEndsDeclared);
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.False(world.Sim.StreakEndUndeclared);

            // Jouée et créditée dans la nouvelle série : le meilleur score du serveur n'a pas bougé.
            int rewards = Rewards(world);
            Assert.True(world.PlayUntil(() => Rewards(world) > rewards, 300));
            Assert.Equal(serverBest, world.Backend.BestStreakScore);
            Assert.Equal(world.Backend.StreakScore, world.Sim.RecordedStreakScore);
            Assert.True(world.Backend.StreakScore <= world.Sim.StreakScore);
        }

        [Fact]
        public void A_death_declared_by_a_summary_that_reaches_the_server_is_not_declared_again()
        {
            // Mort dans une rencontre créditée, en ligne : le résumé porte died, rien d'autre à déclarer.
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Brute, RobotType.Brute });
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 300));
            Assert.True(world.Backend.Summaries[^1].Died);
            world.Step(2);

            Assert.False(world.Sim.StreakEndUndeclared);
            Assert.True(world.StepUntil(() => world.Backend.Requests.Count == 2, 120));
            Assert.False(world.Backend.Requests[^1].StreakEnded);
        }

        [Fact]
        public void A_death_whose_summary_is_not_confirmed_is_declared_too_and_costs_nothing_if_the_server_knew()
        {
            // Mort dans une rencontre créditée pendant une coupure : le résumé est gardé, puis rejoué.
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.ReplaysSummaries = true;
            world.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Brute });
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Robot(1)!.State != RobotState.Arriving, 5));
            Assert.True(world.Kill(1));
            world.Backend.Mode = FakeBackendMode.Offline;
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 300));
            world.Step(2);
            Assert.True(world.Sim.StreakEndUndeclared);

            world.Backend.Mode = FakeBackendMode.Online;
            world.Backend.QueueEncounter(OneScout);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 120));

            // Le résumé rejoué avait déjà clos la série (10 points) : la déclaration ne change rien.
            Assert.True(world.Backend.Requests[^1].StreakEnded);
            Assert.False(world.Sim.StreakEndUndeclared);
            Assert.Equal(10, world.Backend.BestStreakScore);
            Assert.Equal(0, world.Backend.StreakScore);

            // Aucune réponse acceptée n'est revenue au client : le record reste une prédiction (#328).
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);
            Assert.Equal(0, world.Sim.BestStreakScore);
        }
    }
}
