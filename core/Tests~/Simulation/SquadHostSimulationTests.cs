using System.Linq;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.Squad
{
    /// <summary>Section 5 et ADR 0014, point 4 : l'hôte simule les robots d'après l'état du match.</summary>
    public class SquadHostSimulationTests
    {
        // balance/safety.json : max_robots_on_screen ; balance/spawn.json : threat.default_without_location.
        private const int MaxRobotsOnScreen = 12;
        private const int DefaultThreat = 2;

        [Fact]
        public void Nothing_runs_before_the_first_wave_state()
        {
            var world = new SquadHostWorld();

            world.Step(10);

            Assert.Equal(0u, world.Sim.Tick);
            Assert.Empty(world.Sim.Poses);
            Assert.Null(world.Sim.Placement);
            Assert.Equal(0, world.Sim.Resume(new RobotSnapshotMessage(), world.Seats));
        }

        [Fact]
        public void The_scan_is_reported_once_per_wave_with_the_playable_area()
        {
            var world = new SquadHostWorld();

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Scanning, 3));
            world.Step(5);
            world.Sim.ApplyWave(SquadHostWorld.Wave(2, MatchPhase.Scanning, 3));
            world.Step(5);

            Assert.Equal(2, world.Placements.Count);
            Assert.All(world.Placements, p => Assert.Equal(world.Geometry.PlayableArea, p.PlayableAreaM2));
            Assert.All(world.Placements, p => Assert.Empty(p.Robots));
            Assert.Equal(10u, world.Sim.Tick);
        }

        [Fact]
        public void The_encounter_places_the_group_once_and_sends_every_pose_each_step()
        {
            var world = new SquadHostWorld();

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 3, RobotType.Soldier, RobotType.Scout, RobotType.Brute));
            world.Step(3);

            PlacementReportMessage placement = Assert.Single(world.Placements);
            Assert.Equal(new uint[] { 1, 2, 3 }, placement.Robots.Select(r => r.RobotId));
            Assert.Equal(new uint[] { 1, 2, 3 }, world.Sim.Poses.Select(p => p.RobotId));
            Assert.All(world.Sim.Poses, p => Assert.Equal(RobotState.Arriving, p.State));
            Assert.Equal(placement.Robots.Select(r => r.Position), world.Sim.Robots.Robots.Select(r => r.Position));
            Assert.Equal(3, world.Sim.ThreatLevel);
        }

        [Fact]
        public void Never_more_robots_than_the_screen_cap_and_the_rest_comes_later()
        {
            var world = new SquadHostWorld();
            RobotType[] group = Enumerable.Repeat(RobotType.Scout, MaxRobotsOnScreen + 3).ToArray();

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 1, group));
            world.Step();
            Assert.Equal(MaxRobotsOnScreen, world.Sim.Robots.Robots.Count);

            for (uint id = 1; id <= 3; id++)
            {
                world.Sim.ApplyKill(new KillConfirmedMessage { RobotId = id, BySeat = 2 });
            }

            world.Step(SquadHostWorld.Steps(1.5f));
            Assert.Equal(new uint[] { 13, 14, 15 }, world.Placements.Last().Robots.Select(r => r.RobotId));
        }

        [Fact]
        public void Server_health_is_copied_and_a_kill_destroys_the_robot_for_its_shooter()
        {
            var world = new SquadHostWorld();
            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 1, RobotType.Soldier, RobotType.Soldier));
            world.Step(SquadHostWorld.Steps(1f));

            world.Sim.ApplyRobotDamaged(new RobotDamagedMessage { RobotId = 1, Health = 40, BySeat = 3 });
            world.Sim.ApplyKill(new KillConfirmedMessage { RobotId = 2, ByUserId = "user4" });
            world.Step();

            Assert.Equal(40, world.Sim.Robots.Find(1)!.Health);
            RobotEvent destroyed = Assert.Single(world.Sim.Events, e => e.Kind == RobotEventKind.Destroyed);
            Assert.Equal((2u, "user4"), (destroyed.RobotId, destroyed.PlayerId));
            world.Step(SquadHostWorld.Steps(1f));
            Assert.Equal(new uint[] { 1 }, world.Sim.Poses.Select(p => p.RobotId));
        }

        [Fact]
        public void Only_connected_living_seats_are_targeted()
        {
            var world = new SquadHostWorld();
            world.Set(1, status: PlayerStatus.Downed);
            world.Set(2, connected: false);
            world.Set(4, status: PlayerStatus.Recovering);

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 5, RobotType.Soldier, RobotType.Soldier, RobotType.Scout));
            world.Step(SquadHostWorld.Steps(15f));

            Assert.NotEmpty(world.Intents);
            Assert.All(world.Intents, i => Assert.Equal(3u, i.Intent.TargetSeat));
            Assert.All(world.Sim.Poses, p => Assert.Contains(p.TargetSeat, new uint[] { 0, 3 }));
        }

        [Fact]
        public void A_new_wave_clears_the_robots_and_the_default_threat_applies_without_threat_level()
        {
            var world = new SquadHostWorld();
            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 0, RobotType.Soldier));
            world.Step();
            Assert.Equal(DefaultThreat, world.Sim.ThreatLevel);

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Intermission, 0, RobotType.Soldier));
            world.Step();
            Assert.Single(world.Sim.Poses);
            world.Sim.ApplyWave(SquadHostWorld.Wave(2, MatchPhase.Scanning, 4));
            world.Step();

            Assert.Empty(world.Sim.Poses);
            Assert.Equal(4, world.Sim.ThreatLevel);
        }
    }
}
