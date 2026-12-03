using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Squad
{
    /// <summary>Section 5 : « si l'hôte se déconnecte, le serveur désigne le membre le plus ancien. Il
    /// reprend depuis le dernier instantané des robots. » ADR 0014, points 2 à 4.</summary>
    public class SquadHostMigrationTests
    {
        private const float SoldierAimSeconds = 1.0f;
        private const float SoldierCooldownSeconds = 3.0f;

        private static readonly WaveStateMessage Soldiers = SquadHostWorld.Wave(1, MatchPhase.Encounter, 3, RobotType.Soldier, RobotType.Soldier, RobotType.Soldier);

        [Fact]
        public void A_robot_taken_over_mid_aim_keeps_its_aim_and_fires_after_a_full_cooldown_not_sooner()
        {
            var old = new SquadHostWorld(seed: 11);
            old.Sim.ApplyWave(Soldiers);
            Robot? aiming = null;
            while (aiming == null)
            {
                old.Step();
                aiming = old.Sim.Robots.Robots.FirstOrDefault(r => r.State == RobotState.Aiming && r.AimProgress >= 0.5f);
            }

            uint id = aiming.Id;
            RobotSnapshotMessage snapshot = old.Snapshot();
            var next = new SquadHostWorld(hostSeat: 2, seed: 99);
            next.Sim.ApplyWave(Soldiers);
            Assert.Equal(3, next.Sim.Resume(snapshot, next.Seats));
            Robot resumed = next.Sim.Robots.Find(id)!;
            Assert.Equal((RobotState.Aiming, aiming.AimProgress, aiming.Yaw, aiming.Position), (resumed.State, resumed.AimProgress, resumed.Yaw, resumed.Position));
            Assert.Equal(aiming.TargetPlayerId, resumed.TargetPlayerId);
            Assert.Equal(old.Sim.Tick, next.Sim.Tick);

            int oldSteps = StepsToFire(old, id);
            int nextSteps = StepsToFire(next, id);

            // Décision de l'orchestrateur (#23) : le nouvel hôte ne connaît pas la cadence que le serveur garde ; le
            // robot repris se comporte comme s'il venait de tirer et ne tire qu'au bout de sa pause pleine.
            Assert.InRange(oldSteps, 1, SquadHostWorld.Steps(SoldierAimSeconds / 2f) + 1);
            Assert.InRange(nextSteps, SquadHostWorld.Steps(SoldierCooldownSeconds), SquadHostWorld.Steps(SoldierCooldownSeconds) + 1);
            Assert.Empty(next.Placements);
        }

        [Fact]
        public void A_taken_over_robot_aiming_at_a_disconnected_seat_gives_up_and_retargets()
        {
            var old = new SquadHostWorld(seed: 11);
            old.Sim.ApplyWave(Soldiers);
            while (!old.Sim.Poses.Any(p => p.State == RobotState.Aiming))
            {
                old.Step();
            }

            RobotSnapshotMessage snapshot = old.Snapshot();
            uint lost = snapshot.Robots.First(p => p.State == RobotState.Aiming).TargetSeat;
            var next = new SquadHostWorld(hostSeat: lost == 2 ? 3u : 2u);
            next.Set(lost, connected: false);
            next.Sim.ApplyWave(Soldiers);
            next.Sim.Resume(snapshot, next.Seats);
            next.Step(SquadHostWorld.Steps(10f));

            Assert.NotEmpty(next.Intents);
            Assert.DoesNotContain(next.Intents, i => i.Intent.TargetSeat == lost);
        }

        [Fact]
        public void Resume_skips_destroyed_dead_unknown_and_present_robots_and_falls_back_to_the_user_id()
        {
            var world = new SquadHostWorld();
            world.Sim.ApplyWave(Soldiers);
            world.Sim.ApplyKill(new KillConfirmedMessage { RobotId = 2, BySeat = 1 });
            world.Sim.ApplyRobotDamaged(new RobotDamagedMessage { RobotId = 3, Health = 30, ByUserId = "user1" });
            RobotPoseData Pose(uint id, RobotState state) => new RobotPoseData { RobotId = id, Position = new Vector3(id, 0f, 6f), State = state, TargetUserId = "user4" };
            var snapshot = new RobotSnapshotMessage
            {
                Tick = 500,
                Robots = new[] { Pose(1, RobotState.Destroyed), Pose(2, RobotState.Advancing), Pose(3, RobotState.InCover), Pose(9, RobotState.Advancing), Pose(3, RobotState.Advancing) },
            };

            Assert.Equal(1, world.Sim.Resume(snapshot, world.Seats));

            Robot robot = Assert.Single(world.Sim.Robots.Robots);
            Assert.Equal((3u, 30, RobotState.InCover, "user4"), (robot.Id, robot.Health, robot.State, robot.TargetPlayerId));
            world.Step();
            Assert.Equal(501u, world.Sim.Tick);
            Assert.Empty(world.Placements); // 1 détruit dans l'instantané, 2 tué, 3 repris : rien à placer
        }

        [Fact]
        public void A_robot_destroyed_in_the_snapshot_stays_destroyed_without_its_kill()
        {
            // L'ancien hôte a vu le robot 2 détruit ; le KillConfirmed n'a pas atteint le nouvel hôte.
            var old = new SquadHostWorld(seed: 11);
            old.Sim.ApplyWave(Soldiers);
            old.Step(SquadHostWorld.Steps(2f));
            RobotSnapshotMessage snapshot = old.Snapshot();
            RobotPoseData killed = snapshot.Robots.Single(p => p.RobotId == 2);
            killed.State = RobotState.Destroyed;

            var next = new SquadHostWorld(hostSeat: 2, seed: 99);
            next.Sim.ApplyWave(Soldiers);
            Assert.Equal(2, next.Sim.Resume(snapshot, next.Seats));
            next.Step(SquadHostWorld.Steps(10f));

            Assert.Null(next.Sim.Robots.Find(2));
            Assert.DoesNotContain(next.Placements.SelectMany(p => p.Robots), r => r.RobotId == 2);
            Assert.DoesNotContain(next.Intents, i => i.Intent.RobotId == 2);
            Assert.Equal(new uint[] { 1, 3 }, next.Sim.Robots.Robots.Select(r => r.Id).OrderBy(id => id));

            // Le groupe suivant repart de zéro : son robot 2 est placé.
            next.Sim.ApplyWave(SquadHostWorld.Wave(2, MatchPhase.Encounter, 3, RobotType.Soldier, RobotType.Soldier, RobotType.Soldier));
            next.Step();
            Assert.NotNull(next.Sim.Robots.Find(2));
        }

        [Fact]
        public void A_destroyed_pose_does_not_touch_a_robot_already_simulated_here()
        {
            var world = new SquadHostWorld();
            world.Sim.ApplyWave(Soldiers);
            world.Step();
            Robot present = world.Sim.Robots.Find(1)!;
            int health = present.Health;
            var snapshot = new RobotSnapshotMessage { Tick = 1, Robots = new[] { new RobotPoseData { RobotId = 1, State = RobotState.Destroyed } } };

            Assert.Equal(0, world.Sim.Resume(snapshot, world.Seats));
            world.Step();

            Assert.Same(present, world.Sim.Robots.Find(1));
            Assert.Equal(health, present.Health);
        }

        [Theory]
        [InlineData(1u, 2)]
        [InlineData(5u, 3)]
        public void The_threat_level_of_the_wave_sets_the_attack_tokens(uint threat, int tokens)
        {
            var world = new SquadHostWorld();
            for (uint seat = 2; seat <= 4; seat++)
            {
                world.Set(seat, connected: false);
            }

            int most = 0;
            world.AfterStep = () => most = System.Math.Max(most, world.Sim.Robots.Robots.Count(r => r.HasAttackToken));
            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, threat, Enumerable.Repeat(RobotType.Brute, 6).ToArray()));
            world.Step(SquadHostWorld.Steps(40f));

            Assert.Equal(tokens, most);
        }

        [Fact]
        public void Same_seed_and_same_inputs_give_the_same_outputs()
        {
            string Run(ulong seed)
            {
                var world = new SquadHostWorld(seed: seed);
                var trace = new System.Text.StringBuilder();
                world.AfterStep = () => trace.Append(world.Trace()).Append('|');
                world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 4, RobotType.Soldier, RobotType.Scout, RobotType.Marksman, RobotType.Brute));
                world.Step(SquadHostWorld.Steps(8f));
                world.Sim.ApplyRobotDamaged(new RobotDamagedMessage { RobotId = 1, Health = 10, BySeat = 2 });
                world.Step(SquadHostWorld.Steps(8f));
                return trace + string.Join(",", world.Intents.Select(i => $"{i.Tick}:{i.Intent.RobotId}:{i.Intent.TargetSeat}:{i.Intent.Muzzle}:{i.Intent.ShotSeq}"));
            }

            Assert.Equal(Run(5), Run(5));
            Assert.NotEqual(Run(5), Run(6));
        }

        private static int StepsToFire(SquadHostWorld world, uint id)
        {
            int steps = 0;
            int before = world.Intents.Count;
            while (!world.Intents.Skip(before).Any(i => i.Intent.RobotId == id))
            {
                world.Step();
                steps++;
                Assert.True(steps < SquadHostWorld.Steps(5f), "le robot tire");
            }

            return steps;
        }
    }
}
