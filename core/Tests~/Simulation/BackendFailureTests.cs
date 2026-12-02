using System;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Section 5, « Solo » : le jeu reste jouable hors connexion. Un serveur qui ne répond pas, qui
    /// lève ou qui répond trop tard ne fige jamais la partie et ne fait jamais sortir d'exception d'un pas.
    /// </summary>
    public class BackendFailureTests
    {
        /// <summary>Délai de garde par défaut : 10 s, soit 300 pas.</summary>
        private const int TimeoutSteps = 300;

        /// <summary>Le scan dure 3 s : la première demande part au pas 90.</summary>
        private const int FirstRequestStep = 90;

        private static BackendResult<Encounter> OneScout(int number)
        {
            return BackendResult<Encounter>.Success(StubBackend.Encounter("stub-" + number, 7, RobotType.Scout));
        }

        private static SimWorld World(StubBackend backend, GameSimulationOptions? options = null)
        {
            return new SimWorld(SimWorld.OpenRoom(), options: options, backend: backend);
        }

        [Fact]
        public void The_guard_delay_is_10_seconds_by_default_and_must_be_positive()
        {
            Assert.Equal(10.0, new GameSimulationOptions().BackendTimeoutSeconds);
            foreach (double seconds in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
            {
                var options = new GameSimulationOptions { BackendTimeoutSeconds = seconds };
                Assert.Throws<ArgumentOutOfRangeException>(() => World(new StubBackend(), options));
            }
        }

        [Fact]
        public void An_encounter_request_that_never_answers_falls_back_to_a_local_group_after_10_seconds()
        {
            var answer = new TaskCompletionSource<BackendResult<Encounter>>();
            var backend = new StubBackend { OnRequest = request => answer.Task };
            SimWorld world = World(backend);

            world.Step(FirstRequestStep + TimeoutSteps - 1);
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);
            Assert.Empty(world.Sim.Robots);

            world.Step();
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.NotEmpty(world.Sim.Robots);
            Assert.False(world.Sim.IsEncounterCredited);
            GameEvent offline = Assert.Single(world.Of(GameEventKind.PlayingOffline));
            Assert.Equal((uint)(FirstRequestStep + TimeoutSteps), offline.Step);
            Assert.Equal((int)BackendErrorCode.Offline, offline.Detail);
            Assert.Equal(BackendErrorCode.Offline, world.Sim.LastBackendError);
        }

        [Fact]
        public void An_answer_that_comes_at_the_last_step_of_the_guard_delay_is_still_used()
        {
            var answer = new TaskCompletionSource<BackendResult<Encounter>>();
            var backend = new StubBackend { OnRequest = request => answer.Task };
            SimWorld world = World(backend);
            world.Step(FirstRequestStep + TimeoutSteps - 1);

            answer.SetResult(OneScout(1));
            world.Step();

            Assert.True(world.Sim.IsEncounterCredited);
            Assert.Equal(0, world.Count(GameEventKind.PlayingOffline));
            Assert.Single(world.Sim.Robots);
        }

        [Fact]
        public void A_late_answer_after_the_guard_delay_is_not_played_and_only_its_id_is_remembered()
        {
            var answer = new TaskCompletionSource<BackendResult<Encounter>>();
            var late = World(new StubBackend { OnRequest = request => answer.Task });
            var never = World(new StubBackend { OnRequest = request => new TaskCompletionSource<BackendResult<Encounter>>().Task });
            late.Step(FirstRequestStep + TimeoutSteps + 30);
            never.Step(FirstRequestStep + TimeoutSteps + 30);

            answer.SetResult(OneScout(1));
            late.Step(60);
            never.Step(60);

            // La partie qui reçoit la réponse en retard joue exactement comme celle qui ne la reçoit jamais :
            // mêmes événements, même état de jeu.
            Assert.Equal(never.Log, late.Log);
            Assert.Equal(never.Sim.StreakScore, late.Sim.StreakScore);
            Assert.Equal(never.Sim.TotalXp, late.Sim.TotalXp);
            Assert.Equal(never.Sim.EncounterPhase, late.Sim.EncounterPhase);
            Assert.False(late.Sim.IsEncounterCredited);
            Assert.Single(late.Of(GameEventKind.GroupStarted));

            // Seule différence (ADR 0006) : l'identifiant de cette rencontre, que le serveur a ouverte, est
            // retenu ; s'il la redélivre, elle ne passera pas pour une rencontre nouvelle. L'empreinte le voit.
            Assert.NotEqual(never.Sim.ComputeFingerprint(), late.Sim.ComputeFingerprint());
        }

        [Fact]
        public void An_answer_that_arrives_during_a_long_pause_is_used_at_the_resume()
        {
            // La pause dure 20 s, deux fois le délai de garde : il ne compte que les pas de jeu.
            var answer = new TaskCompletionSource<BackendResult<Encounter>>();
            SimWorld world = World(new StubBackend { OnRequest = request => answer.Task });
            world.Step(FirstRequestStep + 10);
            world.Pose.IsTracking = false;
            world.Step(300);
            answer.SetResult(OneScout(1));
            world.Step(300);
            world.Pose.IsTracking = true;
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);

            world.Step(new PlayerInput(resume: true));
            world.Step();

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.Equal(0, world.Count(GameEventKind.PlayingOffline));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_request_that_throws_or_returns_null_never_escapes_a_step_and_gives_a_local_group(bool returnsNull)
        {
            var backend = new StubBackend
            {
                OnRequest = request => returnsNull ? null! : throw new InvalidOperationException("réseau en panne"),
            };
            SimWorld world = World(backend);

            world.Step(FirstRequestStep + 1);

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.NotEmpty(world.Sim.Robots);
            Assert.Equal(BackendErrorCode.Unknown, world.Sim.LastBackendError);
            Assert.Equal((int)BackendErrorCode.Unknown, Assert.Single(world.Of(GameEventKind.PlayingOffline)).Detail);
        }

        [Fact]
        public void An_online_check_that_throws_counts_as_offline()
        {
            var backend = new StubBackend { OnIsOnline = () => throw new InvalidOperationException("état inconnu") };
            SimWorld world = World(backend);

            world.Step(FirstRequestStep);

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.Empty(backend.Requests);
            Assert.Equal(BackendErrorCode.Offline, world.Sim.LastBackendError);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Entering_a_cell_that_throws_or_never_answers_gives_a_local_group(bool throws)
        {
            var backend = new StubBackend
            {
                OnEnterCell = cell => throws ? throw new InvalidOperationException("panne") : new TaskCompletionSource<BackendResult<CellInfo>>().Task,
            };
            SimWorld world = World(backend, new GameSimulationOptions { Cell = "891f1d48a37ffff" });

            world.Step(FirstRequestStep + (throws ? 1 : TimeoutSteps));

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.Equal(throws ? BackendErrorCode.Unknown : BackendErrorCode.Offline, world.Sim.LastBackendError);
            Assert.Empty(backend.Requests);
        }
    }
}
