using System.Linq;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Section 5, « Solo » : « Hors connexion : le jeu reste jouable avec des groupes générés localement,
    /// sans score ni progression. » Décision de l'orchestrateur : le score de série et le multiplicateur
    /// restent calculés et affichés pour la partie en cours, mais rien n'est enregistré.
    /// </summary>
    public class OfflineScoreTests
    {
        private static BackendResult<Encounter> OneScout(int number)
        {
            return BackendResult<Encounter>.Success(StubBackend.Encounter("stub-" + number, 7, RobotType.Scout));
        }

        /// <summary>Détruit le premier robot vivant du groupe en cours, une fois son Arrivée finie.</summary>
        private static void DestroyOne(SimWorld world)
        {
            Assert.True(world.StepUntil(() => world.Sim.Robots.Any(robot => robot.State != RobotState.Arriving), 5));
            Assert.True(world.Kill(world.Sim.Robots.First(robot => robot.State != RobotState.Destroyed).Id));
        }

        [Fact]
        public void Offline_the_streak_is_shown_but_nothing_is_recorded()
        {
            // Profil : meilleur score 15, 890 points d'expérience (niveau 2, à 10 points du niveau 3).
            var options = new GameSimulationOptions { TotalXp = 890, BestStreakScore = 15 };
            var world = new SimWorld(SimWorld.OpenRoom(), mode: FakeBackendMode.Offline, options: options);
            world.StartFirstGroup();
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.False(Assert.Single(world.Of(GameEventKind.GroupStarted)).Flag);

            DestroyOne(world);
            DestroyOne(world);

            // Le score et le multiplicateur de la partie en cours sont calculés et affichés…
            int shown = world.Of(GameEventKind.RobotDestroyed).Sum(e => e.Amount);
            Assert.True(shown >= 21, $"{shown} points");
            Assert.Equal(shown, world.Sim.StreakScore);
            Assert.Equal(2, world.Sim.StreakKills);
            Assert.Equal(1.2f, world.Sim.Multiplier);

            // … mais rien n'est enregistré : ni score, ni meilleur score, ni expérience, ni niveau.
            Assert.Equal(0, world.Sim.RecordedStreakScore);
            Assert.Equal(15, world.Sim.BestStreakScore);
            Assert.Equal(15, world.Sim.PredictedBestStreakScore);
            Assert.Equal(0, world.Sim.ConfirmedStreakScore);
            Assert.Equal(890, world.Sim.TotalXp);
            Assert.Equal(2, world.Sim.Level);
            Assert.Equal(0, world.Count(GameEventKind.LevelUp));
            Assert.Equal(0, world.Count(GameEventKind.WeaponUnlocked));

            // Le joueur ne bouge plus : les robots restants le tuent. La fin de série le dit « non enregistrée ».
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 180));
            GameEvent died = world.Of(GameEventKind.PlayerDied)[0];
            Assert.True(died.Amount >= shown);
            Assert.Equal(0, died.Detail);
            Assert.True(died.Flag);
            Assert.Equal(died.Amount, world.Sim.LastStreakScore);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(15, world.Sim.BestStreakScore);
            Assert.Equal(890, world.Sim.TotalXp);

            // Aucun résumé n'est parti, aucune récompense n'a été attendue.
            Assert.Equal(0, world.Backend.CompleteCalls);
            Assert.Equal(0, world.Count(GameEventKind.RewardReceived));
        }

        [Fact]
        public void Online_the_whole_streak_is_recorded_and_its_end_says_so()
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Brute });
            world.StartFirstGroup();
            DestroyOne(world);
            Assert.Equal(10, world.Sim.StreakScore);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);
            Assert.Equal(0, world.Sim.BestStreakScore);

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 120));

            GameEvent died = world.Of(GameEventKind.PlayerDied)[0];
            Assert.Equal(10, died.Amount);
            Assert.Equal(10, died.Detail);
            Assert.False(died.Flag);
            Assert.Equal(10, world.Sim.PredictedLastStreakRecordedScore);

            // Enregistré quand le serveur a accepté le résumé qui porte la mort.
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            world.Step();
            Assert.True(Assert.Single(world.Of(GameEventKind.RewardReceived)).Flag);
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(10, world.Sim.BestStreakScore);
        }

        [Fact]
        public void A_streak_played_partly_offline_records_only_its_credited_part()
        {
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count));
            backend.OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Success(
                new EncounterReward { Points = 10, XpTotal = 10, Level = 1, StreakScore = 10, Multiplier = 1.1f }));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend);
            world.StartFirstGroup();
            DestroyOne(world);
            world.Step();
            Assert.True(Assert.Single(world.Of(GameEventKind.RewardReceived)).Flag);

            // Le serveur disparaît : le deuxième groupe est local.
            backend.OnIsOnline = () => false;
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            Assert.False(world.Sim.IsEncounterCredited);
            DestroyOne(world);

            long shown = world.Sim.StreakScore;
            Assert.True(shown > 10);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(10, world.Sim.BestStreakScore);
            Assert.Equal(10, world.Sim.TotalXp);

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 180));
            GameEvent died = world.Of(GameEventKind.PlayerDied)[0];
            Assert.True(died.Amount >= shown);
            Assert.Equal(10, died.Detail);
            Assert.True(died.Flag);
            Assert.Equal(10, world.Sim.BestStreakScore);
            Assert.Single(backend.Summaries);
        }

        [Fact]
        public void A_summary_refused_by_the_server_takes_its_points_out_of_the_recorded_score()
        {
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Implausible)),
            };
            backend.OnRequest = request => Task.FromResult(OneScout(backend.Requests.Count));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend);
            world.StartFirstGroup();
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);

            Assert.True(world.Kill(1));
            world.Step();

            Assert.Single(backend.Summaries);
            Assert.False(Assert.Single(world.Of(GameEventKind.RewardReceived)).Flag);
            Assert.Equal(10, world.Sim.StreakScore);
            Assert.Equal(0, world.Sim.RecordedStreakScore);
            Assert.Equal(0, world.Sim.BestStreakScore);
            Assert.Equal(0, world.Sim.TotalXp);
        }

        [Fact]
        public void A_refusal_that_comes_after_the_death_corrects_the_score_of_the_streak_that_ended()
        {
            var answer = new TaskCompletionSource<BackendResult<EncounterReward>>();
            var backend = new StubBackend { OnComplete = summary => answer.Task };
            backend.OnRequest = request => Task.FromResult(BackendResult<Encounter>.Success(
                StubBackend.Encounter("stub", 7, RobotType.Scout, RobotType.Brute)));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend, options: new GameSimulationOptions { BestStreakScore = 4 });
            world.StartFirstGroup();
            DestroyOne(world);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 120));
            Assert.True(Assert.Single(backend.Summaries).Died);
            Assert.Equal(10, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);

            // Rien n'est confirmé avant la réponse : le record du profil reste le seul record (#328).
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(4, world.Sim.BestStreakScore);

            answer.SetResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Implausible));
            world.Step(2);

            Assert.Equal(10, world.Sim.LastStreakScore);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(0, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(4, world.Sim.BestStreakScore);
            Assert.Equal(4, world.Sim.PredictedBestStreakScore);
        }
    }
}
