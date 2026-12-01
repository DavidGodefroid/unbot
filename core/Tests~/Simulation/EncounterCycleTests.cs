using System;
using System.Numerics;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Cycle des groupes (section 2, « Monde permanent », et section 5, « Solo ») : demande
    /// au serveur à la fin du scan, repli local hors connexion ou sur erreur, robots non placés.</summary>
    public class EncounterCycleTests
    {
        private const string Cell = "891f1d48a37ffff";

        private static SimWorld Street(FakeBackendMode mode = FakeBackendMode.Online, string cell = "")
        {
            return new SimWorld(FakeWorldGeometry.Street(), mode: mode, options: new GameSimulationOptions { Cell = cell });
        }

        /// <summary>Pièce de 2 × 2 m : 4 m² de sol, mais aucun point d'apparition à 3 m du joueur.</summary>
        private static SimWorld Closet(FakeBackendMode mode)
        {
            var closet = new FakeWorldGeometry(-1f, -1f, 1f, 1f);
            closet.AddWalls(2.5f);
            closet.PlayerPosition = new Vector3(0f, 1.6f, 0f);
            return new SimWorld(closet, mode: mode);
        }

        [Fact]
        public void No_robot_and_no_request_before_the_scan_ends()
        {
            SimWorld world = Street();

            world.Step(89);

            Assert.Equal(EncounterPhase.None, world.Sim.EncounterPhase);
            Assert.Empty(world.Sim.Robots);
            Assert.Equal(0, world.Sim.Wave);
            Assert.Equal(0, world.Backend.EncounterRequests);

            world.Step();
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);
            Assert.Equal(1, world.Backend.EncounterRequests);
        }

        [Fact]
        public void Online_the_server_composes_the_group_and_the_encounter_is_credited()
        {
            SimWorld world = Street();

            world.Step(91);

            // Section 2 : 6 à 12 robots au-delà de 100 m² (la rue en a 168 de jouables) ; docs/rpc.md : menace 2 sans cellule.
            Encounter delivered = Assert.Single(world.Backend.Delivered);
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.InRange(world.Sim.Robots.Count, 6, 12);
            Assert.Equal(delivered.Robots.Count, world.Sim.PlacedRobots + world.Sim.UnplacedRobots);
            Assert.Equal(world.Sim.Robots.Count, world.Sim.PlacedRobots);
            Assert.Equal(1, world.Sim.Wave);
            Assert.Equal(2, world.Sim.ThreatLevel);
            Assert.Equal(0, world.Backend.EnterCellCalls);
            GameEvent started = Assert.Single(world.Of(GameEventKind.GroupStarted));
            Assert.Equal(91u, started.Step);
            Assert.Equal(1u, started.Id);
            Assert.Equal(world.Sim.PlacedRobots, started.Amount);
            Assert.Equal(world.Sim.UnplacedRobots, started.Detail);
            Assert.True(started.Flag);
            Assert.Equal(0, world.Count(GameEventKind.PlayingOffline));
        }

        [Fact]
        public void With_a_cell_the_threat_comes_from_enter_cell_then_from_the_encounter()
        {
            SimWorld world = Street(cell: Cell);
            world.Backend.ThreatLevel = 4;

            world.Step(90);
            Assert.Equal(EncounterPhase.EnteringCell, world.Sim.EncounterPhase);
            Assert.Equal(0, world.Sim.CellThreatLevel);

            world.Step();
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);
            Assert.Equal(4, world.Sim.CellThreatLevel);

            world.Step();
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.Equal(4, world.Sim.ThreatLevel);
            Assert.Equal(1, world.Backend.EnterCellCalls);
        }

        [Fact]
        public void A_response_is_used_at_the_first_step_after_it_arrives()
        {
            SimWorld world = Street();
            world.Backend.LatencySteps = 10;

            world.Step(99);
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);
            Assert.Empty(world.Sim.Robots);

            world.Step();
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.Equal(100u, world.Of(GameEventKind.GroupStarted)[0].Step);
        }

        [Fact]
        public void A_response_that_arrives_during_a_pause_waits_for_the_resume()
        {
            SimWorld world = Street();
            world.Backend.LatencySteps = 5;
            world.Step(91);
            world.Pose.IsTracking = false;
            world.Step(60);
            world.Pose.IsTracking = true;

            Assert.Equal(0, world.Backend.PendingResponses);
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);

            world.Step(new PlayerInput(resume: true));
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);

            world.Step();
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
        }

        [Fact]
        public void Offline_the_group_is_generated_locally_with_the_default_threat_and_nothing_is_credited()
        {
            SimWorld world = Street(FakeBackendMode.Offline, Cell);

            world.Step(90);

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.InRange(world.Sim.Robots.Count, 6, 12);
            Assert.Equal(2, world.Sim.ThreatLevel);
            Assert.Equal(1, world.Sim.Wave);
            Assert.Equal(BackendErrorCode.Offline, world.Sim.LastBackendError);
            Assert.Equal((int)BackendErrorCode.Offline, Assert.Single(world.Of(GameEventKind.PlayingOffline)).Detail);
            Assert.False(Assert.Single(world.Of(GameEventKind.GroupStarted)).Flag);
            Assert.Equal(0, world.Backend.EnterCellCalls + world.Backend.EncounterRequests);
        }

        [Theory]
        [InlineData("", 1)]
        [InlineData(Cell, 0)]
        public void A_server_error_falls_back_to_a_local_group(string cell, int requests)
        {
            SimWorld world = Street(FakeBackendMode.Error, cell);

            world.Step(91);

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.NotEmpty(world.Sim.Robots);
            Assert.Equal(BackendErrorCode.Unknown, world.Sim.LastBackendError);
            Assert.Equal(requests, world.Backend.EncounterRequests);
        }

        [Fact]
        public void A_contract_error_or_a_failed_task_falls_back_to_a_local_group_too()
        {
            var limited = new StubBackend
            {
                OnRequest = request => Task.FromResult(BackendResult<Encounter>.Failure(BackendErrorCode.RateLimited)),
            };
            var broken = new StubBackend
            {
                OnRequest = request => Task.FromException<BackendResult<Encounter>>(new InvalidOperationException("panne")),
            };
            var first = new SimWorld(FakeWorldGeometry.Street(), backend: limited);
            var second = new SimWorld(FakeWorldGeometry.Street(), backend: broken);

            first.Step(91);
            second.Step(91);

            Assert.Equal(BackendErrorCode.RateLimited, first.Sim.LastBackendError);
            Assert.Equal(BackendErrorCode.Unknown, second.Sim.LastBackendError);
            Assert.NotEmpty(first.Sim.Robots);
            Assert.NotEmpty(second.Sim.Robots);

            // docs/rpc.md : surface jouable strictement positive, niveau d'appareil transmis.
            EncounterRequest request = Assert.Single(limited.Requests);
            Assert.Equal(168.24f, request.PlayableAreaM2, 1);
            Assert.Equal(DeviceTier.A, request.DeviceTier);
            Assert.Equal(string.Empty, request.Cell);
        }

        [Theory]
        [InlineData(FakeBackendMode.Online)]
        [InlineData(FakeBackendMode.Offline)]
        public void A_group_with_no_robot_placed_ends_at_once_and_the_next_one_comes_after_20_to_40_seconds(FakeBackendMode mode)
        {
            Assert.Equal(20f, SimWorld.Config.Spawn.NextGroupDelaySeconds.Min);
            Assert.Equal(40f, SimWorld.Config.Spawn.NextGroupDelaySeconds.Max);
            SimWorld world = Closet(mode);

            world.Step(92);

            GameEvent started = Assert.Single(world.Of(GameEventKind.GroupStarted));
            GameEvent ended = Assert.Single(world.Of(GameEventKind.GroupEnded));
            Assert.Equal(0, started.Amount);
            Assert.InRange(started.Detail, 2, 3);
            Assert.False(ended.Flag);
            Assert.Equal(started.Step, ended.Step);
            Assert.Equal(EncounterPhase.Intermission, world.Sim.EncounterPhase);
            Assert.InRange(world.Sim.NextGroupSeconds, 19.9f, 40f);
            Assert.Equal(started.Detail, world.Sim.UnplacedRobots);
            Assert.Empty(world.Sim.Robots);

            world.Step(SimWorld.Steps(300));

            var groups = world.Of(GameEventKind.GroupStarted);
            Assert.InRange(groups.Count, 8, 16);
            for (int i = 1; i < groups.Count; i++)
            {
                Assert.InRange((groups[i].Step - groups[i - 1].Step) / 30.0, 20.0, 40.1);
            }

            // Un groupe vide ne compte pas dans la série et n'envoie aucun résumé.
            Assert.Equal(0, world.Sim.GroupsDestroyedInStreak);
            Assert.Equal(0, world.Backend.CompleteCalls);
            Assert.Null(world.Sim.LastSummary);
            Assert.True(world.Sim.UnplacedRobotsTotal >= 2 * groups.Count);
            Assert.Equal(GameState.Combat, world.Sim.State);
        }
    }
}
