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
        public void An_encounter_with_no_room_to_spawn_is_kept_and_placed_again_every_2_seconds_without_asking_the_server(FakeBackendMode mode)
        {
            // Réduit de 2 × 2 m, cloisonné, au milieu d'une pièce de 12 × 12 m : aucun point à 3 m du joueur.
            Assert.Equal(2.0, new GameSimulationOptions().SpawnRetrySeconds);
            var room = new FakeWorldGeometry(-6f, -6f, 6f, 6f);
            room.AddBox(new Vector3(-1.2f, 0f, -1.2f), new Vector3(1.2f, 2.5f, -1f));
            room.AddBox(new Vector3(-1.2f, 0f, 1f), new Vector3(1.2f, 2.5f, 1.2f));
            room.AddBox(new Vector3(-1.2f, 0f, -1f), new Vector3(-1f, 2.5f, 1f));
            int door = room.AddBox(new Vector3(1f, 0f, -1f), new Vector3(1.2f, 2.5f, 1f));
            room.PlayerPosition = new Vector3(0f, 1.6f, 0f);
            var world = new SimWorld(room, mode: mode);

            world.Step(92);
            GameEvent noRoom = Assert.Single(world.Of(GameEventKind.NoRoomToSpawn));
            Assert.Equal(1u, noRoom.Id);
            Assert.InRange(noRoom.Amount, 2, 3);
            Assert.Equal(EncounterPhase.Placing, world.Sim.EncounterPhase);
            Assert.Equal(noRoom.Amount, world.Sim.UnplacedRobots);
            Assert.Empty(world.Sim.Robots);

            // Cinq minutes sans bouger : la rencontre est gardée, rien n'est redemandé, le message n'est pas répété.
            world.Step(SimWorld.Steps(300));
            Assert.Equal(EncounterPhase.Placing, world.Sim.EncounterPhase);
            Assert.Equal(mode == FakeBackendMode.Online ? 1 : 0, world.Backend.EncounterRequests);
            Assert.Single(world.Of(GameEventKind.NoRoomToSpawn));
            Assert.Equal(0, world.Count(GameEventKind.GroupStarted));
            Assert.Equal(0, world.Count(GameEventKind.GroupEnded));
            Assert.Equal(0, world.Backend.CompleteCalls);
            Assert.Equal(0, world.Sim.UnplacedRobotsTotal);
            Assert.Equal(mode == FakeBackendMode.Online, world.Sim.IsEncounterCredited);

            // Une cloison tombe : au placement suivant, 2 s plus tard au plus, le groupe commence.
            uint opened = world.Sim.StepCount;
            room.RemoveBox(door);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 1, 2.1));
            GameEvent started = world.Of(GameEventKind.GroupStarted)[0];
            Assert.InRange(started.Step - opened, 1u, 60u);
            Assert.Equal(noRoom.Amount, started.Amount + started.Detail);
            Assert.True(started.Amount > 0);
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.Equal(started.Amount, world.Sim.Robots.Count);
            Assert.Equal(mode == FakeBackendMode.Online ? 1 : 0, world.Backend.EncounterRequests);
        }

        [Fact]
        public void A_partly_placed_group_is_completed_once_its_placed_robots_are_destroyed()
        {
            // Salon : 2 robots placés sur un groupe prévu de 5 (ADR 0002). Ils sont détruits : le groupe
            // est terminé et réglé normalement, les 3 autres restant comptés comme non placés.
            var world = new SimWorld(FakeWorldGeometry.LivingRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Scout, RobotType.Scout, RobotType.Scout, RobotType.Scout });
            world.StartFirstGroup();
            GameEvent started = Assert.Single(world.Of(GameEventKind.GroupStarted));
            Assert.InRange(started.Amount, 1, 4);
            Assert.Equal(5, started.Amount + started.Detail);
            Assert.Equal(started.Detail, world.Sim.UnplacedRobots);

            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.GroupEnded) == 1, 60));

            GameEvent ended = world.Of(GameEventKind.GroupEnded)[0];
            Assert.True(ended.Flag);
            Assert.Equal(started.Amount, ended.Amount);
            Assert.Equal(started.Amount, Assert.Single(world.Backend.Summaries).Kills.Count);
            Assert.Equal(1, world.Sim.GroupsDestroyedInStreak);
            Assert.Equal(EncounterPhase.Intermission, world.Sim.EncounterPhase);
            Assert.Equal(0, world.Count(GameEventKind.NoRoomToSpawn));
        }

        [Fact]
        public void A_simulated_player_told_there_is_no_room_walks_away_until_robots_can_appear()
        {
            // Milieu du couloir de 8 m : aucun point à 3 m et hors de vue, ni à plus de 4 m. Au bout, si.
            var world = new SimWorld(FakeWorldGeometry.Corridor(), start: new Vector3(0.1f, 1.6f, 0.1f));

            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.GroupStarted) == 1, 30));

            Assert.Single(world.Of(GameEventKind.NoRoomToSpawn));
            Assert.True(MathF.Abs(world.Pose.Position.Z) > 1f, $"joueur resté en {world.Pose.Position}");
            Assert.Equal(1, world.Backend.EncounterRequests);
            Assert.Equal(0, world.Count(GameEventKind.Paused));
        }

        [Fact]
        public void The_delay_between_two_placements_must_be_positive()
        {
            foreach (double seconds in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
            {
                var options = new GameSimulationOptions { SpawnRetrySeconds = seconds };
                Assert.Throws<ArgumentOutOfRangeException>(() => new SimWorld(SimWorld.OpenRoom(), options: options));
            }
        }
    }
}
