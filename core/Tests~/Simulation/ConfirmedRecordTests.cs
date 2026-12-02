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
    /// #328. Annexe A : « Seules les rencontres en solo et en escouade validées par le serveur
    /// comptent » ; section 2 : « Mort en solo : la série retombe à zéro, score de la série
    /// enregistré ». Le meilleur score (<c>BestStreakScore</c>) et le score enregistré de la dernière
    /// série (<c>LastStreakRecordedScore</c>) ne montent que sur une récompense acceptée ; leur
    /// prédiction est exposée à part. Défaut corrigé : un résumé refusé, ou un backend qui refuse tout
    /// (<c>M2TestBackend</c> répond <c>Offline</c>), laissait le record prédit affiché comme enregistré.
    /// </summary>
    public class ConfirmedRecordTests
    {
        internal const long ProfileBest = 4;

        internal static readonly RobotType[] Scout = { RobotType.Scout };

        internal static readonly RobotType[] ScoutAndBrute = { RobotType.Scout, RobotType.Brute };

        internal static BackendResult<EncounterReward> Accepted(int points, long streakScore, float multiplier)
        {
            return BackendResult<EncounterReward>.Success(new EncounterReward
            {
                Points = points,
                XpTotal = streakScore,
                Level = 1,
                StreakScore = streakScore,
                Multiplier = multiplier,
            });
        }

        internal static BackendResult<EncounterReward> Refused(BackendErrorCode code) => BackendResult<EncounterReward>.Failure(code);

        /// <summary>Partie dont le serveur délivre <paramref name="groups"/> dans l'ordre (le dernier se
        /// répète) et répond <paramref name="answers"/> aux résumés, dans l'ordre (le dernier se répète).</summary>
        internal static (SimWorld World, StubBackend Backend) Game(RobotType[][] groups, params BackendResult<EncounterReward>[] answers)
        {
            var backend = new StubBackend();
            backend.OnRequest = request =>
            {
                RobotType[] group = groups[Math.Min(backend.Requests.Count, groups.Length) - 1];
                return Task.FromResult(BackendResult<Encounter>.Success(StubBackend.Encounter("stub-" + backend.Requests.Count, 7, group)));
            };
            backend.OnComplete = summary => Task.FromResult(answers[Math.Min(backend.Summaries.Count, answers.Length) - 1]);
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend, options: new GameSimulationOptions { BestStreakScore = ProfileBest });
            world.StartFirstGroup();
            return (world, backend);
        }

        /// <summary>Détruit le premier robot de ce type du groupe en cours, une fois son Arrivée finie.</summary>
        internal static void Destroy(SimWorld world, RobotType type)
        {
            Assert.True(world.StepUntil(() => world.Sim.Robots.Any(robot => robot.Type == type && robot.State != RobotState.Arriving), 5));
            Assert.True(world.Kill(world.Sim.Robots.First(robot => robot.Type == type && robot.State != RobotState.Destroyed).Id));
        }

        /// <summary>Détruit l'Éclaireur seul du groupe en cours, attend la réponse, puis le groupe suivant.</summary>
        internal static void ClearScoutGroup(SimWorld world)
        {
            int groups = world.Count(GameEventKind.GroupStarted);
            int answers = world.Count(GameEventKind.RewardReceived);
            Destroy(world, RobotType.Scout);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.RewardReceived) > answers, 1));
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) > groups, 45));
        }

        /// <summary>Détruit l'Éclaireur, puis le joueur immobile meurt sous les tirs de la Brute.</summary>
        internal static void ScoreThenDie(SimWorld world)
        {
            int deaths = world.Count(GameEventKind.PlayerDied);
            Destroy(world, RobotType.Scout);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) > deaths, 180));
        }

        [Fact]
        public void A_lost_response_then_a_death_records_what_the_server_accepted_with_the_death()
        {
            // Rencontre 1 : sa réponse se perd. Rencontre 2 : le joueur meurt ; le serveur, qui avait reçu
            // le premier résumé, rend la série entière : 10 + 11 = 21 points.
            (SimWorld world, StubBackend backend) = Game(
                new[] { Scout, ScoutAndBrute },
                Refused(BackendErrorCode.Offline),
                Accepted(11, 21, 1f));
            ClearScoutGroup(world);
            Assert.Equal(10, world.Sim.UnconfirmedXp);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);
            Assert.Equal(0, world.Sim.ConfirmedStreakScore);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);

            ScoreThenDie(world);
            Assert.True(backend.Summaries[^1].Died);
            Assert.Equal(21, world.Sim.LastStreakScore);
            Assert.Equal(21, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);

            world.Step();
            Assert.True(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(21, world.Sim.LastStreakRecordedScore);
            Assert.Equal(21, world.Sim.BestStreakScore);
            Assert.Equal(21, world.Sim.PredictedBestStreakScore);
            Assert.Equal(0, world.Sim.ConfirmedStreakScore);
        }

        [Fact]
        public void A_refused_summary_that_carries_the_death_keeps_only_what_was_accepted_before()
        {
            (SimWorld world, _) = Game(
                new[] { Scout, ScoutAndBrute },
                Accepted(10, 10, 1.1f),
                Refused(BackendErrorCode.Implausible));
            ClearScoutGroup(world);
            Assert.Equal(10, world.Sim.ConfirmedStreakScore);
            Assert.Equal(10, world.Sim.BestStreakScore);

            ScoreThenDie(world);
            Assert.Equal(21, world.Sim.LastStreakScore);
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(21, world.Sim.PredictedBestStreakScore);
            Assert.Equal(10, world.Sim.BestStreakScore);

            world.Step();
            Assert.False(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(10, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(10, world.Sim.BestStreakScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);
        }

        [Fact]
        public void A_refused_summary_carrying_the_first_death_never_becomes_a_record()
        {
            // Cas relevé : 10 points refusés, le meilleur score affiché restait 10.
            (SimWorld world, _) = Game(new[] { ScoutAndBrute }, Refused(BackendErrorCode.Implausible));
            ScoreThenDie(world);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);
            world.Step();

            Assert.Equal(10, world.Sim.LastStreakScore);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);
            Assert.Equal(ProfileBest, world.Sim.PredictedBestStreakScore);
        }

        [Fact]
        public void A_late_acceptance_of_the_death_still_records_the_streak_that_ended()
        {
            // La réponse au résumé qui porte la mort (21 points) n'arrive qu'après celle du groupe suivant,
            // joué dans la nouvelle série : elle est plus ancienne que la dernière appliquée, mais compte.
            var death = new TaskCompletionSource<BackendResult<EncounterReward>>();
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(BackendResult<Encounter>.Success(backend.Requests.Count == 1
                ? StubBackend.Encounter("stub-1", 7, RobotType.Scout, RobotType.Scout, RobotType.Brute)
                : StubBackend.Encounter("stub-" + backend.Requests.Count, 7, RobotType.Scout)));
            backend.OnComplete = summary => backend.Summaries.Count == 1 ? death.Task : Task.FromResult(Accepted(10, 10, 1.1f));
            var options = new GameSimulationOptions { BestStreakScore = ProfileBest, BackendTimeoutSeconds = 600 };
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend, options: options);
            world.StartFirstGroup();
            Destroy(world, RobotType.Scout);
            ScoreThenDie(world);
            Assert.Equal(21, world.Sim.LastStreakScore);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 120));
            ClearScoutGroup(world);
            Assert.Equal(10, world.Sim.ConfirmedStreakScore);
            Assert.Equal(10, world.Sim.BestStreakScore);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);

            death.SetResult(Accepted(11, 21, 1f));
            world.Step();
            Assert.True(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(21, world.Sim.LastStreakRecordedScore);
            Assert.Equal(21, world.Sim.BestStreakScore);
            Assert.Equal(10, world.Sim.ConfirmedStreakScore);
        }

        [Fact]
        public void A_refused_intermediate_summary_is_never_counted_in_the_record()
        {
            // Rencontre 2 refusée : le serveur clôt sa série. La rencontre 3 repart d'une série neuve.
            (SimWorld world, _) = Game(
                new[] { Scout },
                Accepted(10, 10, 1.1f),
                Refused(BackendErrorCode.Implausible),
                Accepted(10, 10, 1.1f));
            ClearScoutGroup(world);
            Assert.Equal(10, world.Sim.BestStreakScore);

            int answers = world.Count(GameEventKind.RewardReceived);
            Destroy(world, RobotType.Scout);
            Assert.Equal(21, world.Sim.PredictedBestStreakScore);
            Assert.Equal(10, world.Sim.BestStreakScore);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.RewardReceived) > answers, 1));
            Assert.False(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(10, world.Sim.RecordedStreakScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 3, 45));
            ClearScoutGroup(world);
            Assert.True(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(10, world.Sim.ConfirmedStreakScore);
            Assert.Equal(10, world.Sim.BestStreakScore);
        }

        [Theory]
        [InlineData(BackendErrorCode.Offline)]
        [InlineData(BackendErrorCode.Implausible)]
        [InlineData(BackendErrorCode.Unknown)]
        public void A_backend_that_refuses_everything_never_makes_a_record(BackendErrorCode code)
        {
            // Offline : ce que répond M2TestBackend à chaque résumé.
            (SimWorld world, StubBackend backend) = Game(new[] { Scout, Scout, Scout, ScoutAndBrute }, Refused(code));
            for (int group = 0; group < 3; group++)
            {
                ClearScoutGroup(world);
                Assert.Equal(ProfileBest, world.Sim.BestStreakScore);
                Assert.Equal(0, world.Sim.ConfirmedStreakScore);
            }

            ScoreThenDie(world);
            world.Step(2);
            Assert.Equal(4, backend.Summaries.Count);
            Assert.All(world.Of(GameEventKind.RewardReceived), e => Assert.False(e.Flag));
            Assert.True(world.Sim.LastStreakScore >= 10 + 11 + 12 + 13);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);

            // Un refus explicite retire aussi la prédiction ; « Offline » la garde, non confirmée.
            Assert.Equal(code == BackendErrorCode.Offline ? world.Sim.LastStreakScore : ProfileBest, world.Sim.PredictedBestStreakScore);
        }

        [Fact]
        public void A_streak_played_offline_is_never_a_record()
        {
            var world = new SimWorld(SimWorld.OpenRoom(), mode: FakeBackendMode.Offline, options: new GameSimulationOptions { BestStreakScore = ProfileBest });
            world.Backend.QueueEncounter(ScoutAndBrute);
            world.StartFirstGroup();
            Assert.False(world.Sim.IsEncounterCredited);
            ScoreThenDie(world);
            world.Step(2);

            Assert.True(world.Sim.LastStreakScore >= 10);
            Assert.Equal(0, world.Sim.LastStreakRecordedScore);
            Assert.Equal(0, world.Sim.PredictedLastStreakRecordedScore);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);
            Assert.Equal(ProfileBest, world.Sim.PredictedBestStreakScore);
        }

        /// <summary>Partie mêlant réponse perdue, refus, acceptation et mort ; empreinte à chaque pas.</summary>
        private static List<ulong> Replay()
        {
            (SimWorld world, _) = Game(
                new[] { Scout, Scout, Scout, ScoutAndBrute },
                Refused(BackendErrorCode.Offline),
                Refused(BackendErrorCode.Implausible),
                Accepted(12, 12, 1.1f),
                Accepted(13, 25, 1f));
            var trace = new List<ulong>();
            world.AfterStep = () => trace.Add(world.Sim.ComputeFingerprint());
            for (int group = 0; group < 3; group++)
            {
                ClearScoutGroup(world);
            }

            ScoreThenDie(world);
            world.Step(2);
            Assert.Equal(25, world.Sim.LastStreakRecordedScore);
            Assert.Equal(25, world.Sim.BestStreakScore);
            trace.Add((ulong)world.Sim.BestStreakScore);
            trace.Add((ulong)world.Sim.LastStreakRecordedScore);
            trace.Add((ulong)world.Sim.PredictedBestStreakScore);
            return trace;
        }

        [Fact]
        public void The_same_game_replayed_gives_the_same_confirmed_state_step_by_step()
        {
            List<ulong> first = Replay();
            List<ulong> second = Replay();

            Assert.True(first.Count > 100);
            Assert.Equal(first, second);
        }
    }
}
