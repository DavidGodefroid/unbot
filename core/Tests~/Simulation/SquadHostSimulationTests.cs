using Game.Core.Contracts;
using Xunit;

namespace Game.Core.Tests.Squad
{
    /// <summary>Section 5 et ADR 0014, point 4 : l'hôte simule les robots d'après l'état du match.</summary>
    public class SquadHostSimulationTests
    {
        // balance/spawn.json : threat.default_without_location.
        private const int DefaultThreat = 2;

        [Fact]
        public void Nothing_runs_before_the_first_wave_state()
        {
            var world = new SquadHostWorld();

            world.Step(10);

            Assert.Equal(0u, world.Sim.Tick);
            Assert.Empty(world.Sim.Poses);
            Assert.Null(world.Sim.Placement);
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
        public void The_threat_level_comes_from_the_wave_or_defaults_without_it()
        {
            var world = new SquadHostWorld();

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Scanning, 0));
            Assert.Equal(DefaultThreat, world.Sim.ThreatLevel);
            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 5));
            Assert.Equal(5, world.Sim.ThreatLevel);
        }
    }
}
