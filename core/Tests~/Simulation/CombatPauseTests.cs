using System.Linq;
using System.Numerics;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Pause pendant le combat (section 7 et annexe B) : « aucun robot n'agit pendant une
    /// perte de suivi », et rien d'autre n'avance.</summary>
    public class CombatPauseTests
    {
        /// <summary>Rue, joueur simulé, huit secondes de jeu : le premier groupe est là et se bat.</summary>
        private static SimWorld InCombat()
        {
            var world = new SimWorld(FakeWorldGeometry.Street(), seed: 2);
            world.Play(SimWorld.Steps(8));
            world.Pose.Velocity = Vector3.Zero;
            Assert.NotEmpty(world.Sim.Robots);
            return world;
        }

        [Fact]
        public void The_fingerprint_does_not_change_during_a_pause_whatever_the_player_presses()
        {
            SimWorld world = InCombat();
            world.Pose.IsTracking = false;
            world.Step();
            Assert.Equal(GameState.Paused, world.Sim.State);
            Assert.Equal(GameState.Combat, world.Sim.Phase);
            ulong fingerprint = world.Sim.ComputeFingerprint();
            Vector3[] robots = world.Sim.Robots.Select(robot => robot.Position).ToArray();
            int events = world.Log.Count;
            int magazine = world.Sim.Magazine;
            double played = world.Sim.PlaySeconds;

            world.Step(SimWorld.Steps(20), new PlayerInput(triggerHeld: true, triggerPressed: true, reload: true, resume: true));

            Assert.Equal(fingerprint, world.Sim.ComputeFingerprint());
            Assert.Equal(robots, world.Sim.Robots.Select(robot => robot.Position));
            Assert.Equal(events, world.Log.Count);
            Assert.Equal(magazine, world.Sim.Magazine);
            Assert.Equal(played, world.Sim.PlaySeconds);

            // Reprise : le pas qui reprend ne simule rien, le suivant repart.
            world.Pose.IsTracking = true;
            world.Step(new PlayerInput(resume: true));
            Assert.Equal(GameState.Combat, world.Sim.State);
            Assert.Equal(robots, world.Sim.Robots.Select(robot => robot.Position));
            Assert.Equal(played, world.Sim.PlaySeconds);

            world.Step();
            Assert.NotEqual(fingerprint, world.Sim.ComputeFingerprint());
            Assert.True(world.Sim.PlaySeconds > played);
        }

        [Fact]
        public void Too_fast_for_3_seconds_pauses_the_combat_and_2_9_seconds_does_not()
        {
            SimWorld world = InCombat();
            world.Pose.Velocity = new Vector3(4.5f, 0f, 0f);

            // 4,5 m/s = 16,2 km/h, au-dessus des 15 km/h de la section 7.
            world.Step(87);
            Assert.Equal(GameState.Combat, world.Sim.State);

            world.Step(3);
            Assert.Equal(GameState.Paused, world.Sim.State);
            Assert.Equal(PauseReason.Speed, world.Sim.PauseReason);

            // Un joueur en pause ne reçoit aucun dégât, même si un tir était en cours.
            int health = world.Sim.Health;
            world.Step(SimWorld.Steps(10));
            Assert.Equal(health, world.Sim.Health);
        }

        [Fact]
        public void Two_simulations_of_the_same_state_have_the_same_fingerprint_and_a_moved_camera_changes_it()
        {
            SimWorld a = InCombat();
            SimWorld b = InCombat();

            Assert.Equal(a.Sim.ComputeFingerprint(), b.Sim.ComputeFingerprint());
            Assert.Equal(a.Sim.ComputeFingerprint(), a.Sim.ComputeFingerprint());

            b.Pose.Position += new Vector3(0f, 0.001f, 0f);
            Assert.NotEqual(a.Sim.ComputeFingerprint(), b.Sim.ComputeFingerprint());
        }
    }
}
