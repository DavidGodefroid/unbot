using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Xunit;
using static Game.Core.Tests.GameLoop.ConfirmedRecordTests;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// #328, relecture de la pile #332 → #333. Série recommencée par le serveur après un refus
    /// <c>IMPLAUSIBLE</c> (docs/rpc.md : « la série se termine … quand un résumé est rejeté »), plafond
    /// des réponses tardives quand le serveur ignore la déclaration de mort (ADR 0006, 0007), meilleur
    /// score d'avant la série et record de la dernière série (<c>LastStreakRecord</c>), profil rechargé
    /// au retour en ligne.
    /// </summary>
    public class StreakRecordTests
    {
        [Fact]
        public void A_server_that_restarted_its_streak_after_a_refusal_is_followed_down()
        {
            // Six groupes acceptés (10, 21, 33, 46, 60, 75), un refus qui clôt la série du serveur, un groupe
            // accepté à 10, puis la mort dans un groupe dont la réponse rend 21.
            (SimWorld world, _) = ConfirmedRecordTests.Game(
                new[] { Scout, Scout, Scout, Scout, Scout, Scout, Scout, Scout, ScoutAndBrute },
                Accepted(10, 10, 1.1f),
                Accepted(11, 21, 1.2f),
                Accepted(12, 33, 1.3f),
                Accepted(13, 46, 1.4f),
                Accepted(14, 60, 1.5f),
                Accepted(15, 75, 1.6f),
                Refused(BackendErrorCode.Implausible),
                Accepted(10, 10, 1.1f),
                Accepted(11, 21, 1f));
            for (int group = 0; group < 6; group++)
            {
                ClearScoutGroup(world);
            }

            Assert.Equal(75, world.Sim.ConfirmedStreakScore);
            ClearScoutGroup(world);
            Assert.Equal(75, world.Sim.ConfirmedStreakScore);
            ClearScoutGroup(world);
            Assert.Equal(10, world.Sim.ConfirmedStreakScore);
            Assert.Equal(75, world.Sim.BestStreakScore);

            ScoreThenDie(world);
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(75, world.Sim.BestStreakScoreBeforeLastStreak);
            world.Step();
            Assert.True(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(21, world.Sim.LastStreakRecordedScore);
            Assert.Equal(75, world.Sim.BestStreakScore);
            Assert.Equal(75, world.Sim.BestStreakScoreBeforeLastStreak);
            Assert.Equal(StreakRecordState.None, world.Sim.LastStreakRecord);
        }

        [Fact]
        public void A_late_answer_from_a_server_that_ignored_the_death_never_raises_the_best_score()
        {
            // Meilleur score 100. Mort dont la réponse se perd : déclarée à la demande suivante, que ce
            // serveur ignore. La réponse au groupe 2 (110) n'arrive qu'après celle du groupe 3 (120) :
            // ces scores comptent l'ancienne série, plafonnés à la série locale (10, puis 21).
            var late = new TaskCompletionSource<BackendResult<EncounterReward>>();
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(BackendResult<Encounter>.Success(backend.Requests.Count == 1
                ? StubBackend.Encounter("stub-1", 7, ScoutAndBrute)
                : StubBackend.Encounter("stub-" + backend.Requests.Count, 7, Scout)));
            backend.OnComplete = summary => backend.Summaries.Count switch
            {
                1 => Task.FromResult(Refused(BackendErrorCode.Offline)),
                2 => late.Task,
                _ => Task.FromResult(Accepted(11, 120, 1.2f)),
            };
            var options = new GameSimulationOptions { BestStreakScore = 100, BackendTimeoutSeconds = 600 };
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend, options: options);
            world.StartFirstGroup();
            ScoreThenDie(world);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 120));
            Assert.True(backend.Requests[^1].StreakEnded);

            Destroy(world, RobotType.Scout);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 3, 45));
            ClearScoutGroup(world);
            Assert.Equal(100, world.Sim.BestStreakScore);

            late.SetResult(Accepted(10, 110, 1.1f));
            world.Step();
            Assert.True(world.Of(GameEventKind.RewardReceived)[^1].Flag);
            Assert.Equal(100, world.Sim.BestStreakScore);
            Assert.True(world.Sim.ConfirmedStreakScore <= 21);
        }

        [Theory]
        [InlineData(BackendErrorCode.None, StreakRecordState.Confirmed)]
        [InlineData(BackendErrorCode.Offline, StreakRecordState.Pending)]
        [InlineData(BackendErrorCode.Implausible, StreakRecordState.None)]
        public void A_first_scout_then_a_death_in_the_same_group_is_a_pending_record_until_answered(BackendErrorCode answer, StreakRecordState expected)
        {
            // Cas relevé (B1) : le record honnête n'était jamais annoncé.
            (SimWorld world, _) = ConfirmedRecordTests.Game(new[] { ScoutAndBrute }, answer == BackendErrorCode.None ? Accepted(10, 10, 1f) : Refused(answer));
            ScoreThenDie(world);
            Assert.Equal(StreakRecordState.Pending, world.Sim.LastStreakRecord);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScoreBeforeLastStreak);
            Assert.Equal(10, world.Sim.PredictedLastStreakRecordedScore);

            world.Step();
            Assert.Equal(expected, world.Sim.LastStreakRecord);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScoreBeforeLastStreak);
        }

        [Theory]
        [InlineData(BackendErrorCode.Implausible)]
        [InlineData(BackendErrorCode.Unknown)]
        public void A_record_is_not_announced_when_the_summary_that_carries_the_death_is_refused(BackendErrorCode refusal)
        {
            // Groupe 1 accepté (10, plus que le profil) : à la mort, la réponse au résumé qui la porte est
            // attendue. Refusée, le record n'est pas annoncé, même si sa part confirmée bat le profil.
            (SimWorld world, _) = ConfirmedRecordTests.Game(new[] { Scout, ScoutAndBrute }, Accepted(10, 10, 1.1f), Refused(refusal));
            ClearScoutGroup(world);
            ScoreThenDie(world);
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(StreakRecordState.Pending, world.Sim.LastStreakRecord);

            world.Step();
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(StreakRecordState.None, world.Sim.LastStreakRecord);
        }

        [Fact]
        public void A_record_confirmed_after_the_death_is_the_score_to_beat_for_the_next_streak()
        {
            // Cas relevé (B2) : série 1 = 21, confirmée après la mort ; série 2 = 10 n'est pas un record.
            (SimWorld world, _) = ConfirmedRecordTests.Game(
                new[] { Scout, ScoutAndBrute, ScoutAndBrute },
                Refused(BackendErrorCode.Offline),
                Accepted(11, 21, 1f),
                Accepted(10, 10, 1f));
            ClearScoutGroup(world);
            ScoreThenDie(world);
            Assert.Equal(StreakRecordState.Pending, world.Sim.LastStreakRecord);
            world.Step();
            Assert.Equal(StreakRecordState.Confirmed, world.Sim.LastStreakRecord);
            Assert.Equal(21, world.Sim.BestStreakScore);

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 3, 120));
            ScoreThenDie(world);
            Assert.Equal(21, world.Sim.BestStreakScoreBeforeLastStreak);
            Assert.Equal(StreakRecordState.None, world.Sim.LastStreakRecord);
            world.Step();
            Assert.Equal(10, world.Sim.LastStreakRecordedScore);
            Assert.Equal(StreakRecordState.None, world.Sim.LastStreakRecord);
        }

        [Fact]
        public void A_lost_answer_stays_pending_until_a_newer_reward_replaces_it()
        {
            (SimWorld world, _) = ConfirmedRecordTests.Game(new[] { ScoutAndBrute, Scout }, Refused(BackendErrorCode.Offline), Accepted(10, 10, 1.1f));
            ScoreThenDie(world);
            world.Step();
            Assert.Equal(StreakRecordState.Pending, world.Sim.LastStreakRecord);

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 120));
            ClearScoutGroup(world);
            Assert.Equal(StreakRecordState.None, world.Sim.LastStreakRecord);
        }

        [Fact]
        public void The_reloaded_profile_raises_the_best_score_after_lost_answers()
        {
            // Réponse au groupe 1 perdue, mais le serveur l'a reçue (rejeu) : son profil dit 50.
            (SimWorld world, StubBackend backend) = ConfirmedRecordTests.Game(new[] { Scout }, Refused(BackendErrorCode.Offline), Accepted(11, 21, 1.2f));
            backend.OnProfile = () => Task.FromResult(BackendResult<PlayerProfile>.Success(new PlayerProfile { BestStreak = 50 }));
            ClearScoutGroup(world);
            Assert.Equal(0, backend.ProfileCalls);
            Assert.Equal(ProfileBest, world.Sim.BestStreakScore);

            ClearScoutGroup(world);
            Assert.Equal(1, backend.ProfileCalls);
            world.Step();
            Assert.Equal(50, world.Sim.BestStreakScore);
            Assert.Equal(21, world.Sim.ConfirmedStreakScore);

            ClearScoutGroup(world);
            Assert.Equal(1, backend.ProfileCalls);
        }

        [Fact]
        public void A_profile_that_never_answers_is_dropped_after_the_timeout()
        {
            (SimWorld world, StubBackend backend) = ConfirmedRecordTests.Game(new[] { Scout }, Refused(BackendErrorCode.Offline), Accepted(11, 21, 1.2f));
            var never = new TaskCompletionSource<BackendResult<PlayerProfile>>();
            backend.OnProfile = () => never.Task;
            ClearScoutGroup(world);
            ClearScoutGroup(world);
            world.Step((int)(new GameSimulationOptions().BackendTimeoutSeconds * GameSimulation.StepsPerSecond) + 1);
            never.SetResult(BackendResult<PlayerProfile>.Success(new PlayerProfile { BestStreak = 50 }));
            world.Step();
            Assert.Equal(21, world.Sim.BestStreakScore);
        }
    }
}
