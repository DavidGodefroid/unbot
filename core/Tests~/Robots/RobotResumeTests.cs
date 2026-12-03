using System;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>ADR 0014, point 3 : reprise d'un robot depuis un instantané, état par état (annexe B),
    /// sans rejouer l'Arrivée et sans tirer plus tôt que la cadence.</summary>
    public class RobotResumeTests
    {
        // Valeurs de balance/robots.json.
        private const float SoldierAimSeconds = 1.0f;
        private const float SoldierCooldownSeconds = 3.0f;
        private const float ScoutAimSeconds = 1.2f;
        private const float ScoutCooldownSeconds = 2.5f;
        private const int SoldierHealth = 100;

        private static RobotWorld World()
        {
            return new RobotWorld().Player("p1", 0f, 0f);
        }

        private static Robot Resume(
            RobotWorld world, RobotState state, uint id = 1, RobotType type = RobotType.Soldier, float x = 0f, float aim = 0f, string? target = "p1", int health = 60)
        {
            float y = type == RobotType.Scout ? 2f : 0f;
            return world.System.Resume(new RobotResume(id, type, new Vector3(x, y, 6f), 2.5f, state, target, aim, health), world.Threat);
        }

        private static int StepsToFirstShot(RobotWorld world)
        {
            return world.TickUntil(() => world.Of(RobotEventKind.Fired).Count > 0, 20f) + 1;
        }

        [Fact]
        public void A_resumed_robot_keeps_its_pose_health_and_target_without_any_event()
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.Advancing);

            Assert.Equal(new Vector3(0f, 0f, 6f), robot.Position);
            Assert.Equal(2.5f, robot.Yaw);
            Assert.Equal(60, robot.Health);
            Assert.Equal("p1", robot.TargetPlayerId);
            Assert.Equal(RobotState.Advancing, robot.State);
            Assert.Empty(world.Events);
        }

        [Fact]
        public void A_robot_resumed_while_arriving_does_not_replay_its_arrival()
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.Arriving);
            Assert.Equal(RobotState.Advancing, robot.State);
            world.Tick();

            Assert.Empty(world.Of(RobotEventKind.Arrived));
            Assert.True(world.System.ApplyDamage(robot.Id, 10, "p1"), "pas d'invulnérabilité d'arrivée rejouée");
        }

        [Fact]
        public void A_robot_resumed_while_advancing_waits_a_full_cooldown_then_a_full_aim()
        {
            RobotWorld world = World();

            Resume(world, RobotState.Advancing);

            int earliest = RobotWorld.Steps(SoldierCooldownSeconds + SoldierAimSeconds);
            Assert.InRange(StepsToFirstShot(world), earliest, earliest + 3);
        }

        [Fact]
        public void A_robot_resumed_in_cover_waits_there_for_a_token_then_steps_out_and_aims()
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.InCover);
            Assert.Equal(RobotState.InCover, robot.State);
            Assert.True(world.TickUntil(robot, RobotState.Aiming, 5f) >= RobotWorld.Steps(SoldierCooldownSeconds) - 1, "jeton demandé après la pause");

            Assert.InRange(Vector3.Distance(robot.Position, new Vector3(0f, 0f, 6f)), 0f, 0.6f + 1e-3f);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(0.5f)]
        [InlineData(0.9f)]
        public void A_robot_resumed_while_aiming_continues_its_aim_and_fires_after_its_cooldown(float progress)
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.Aiming, aim: progress);

            Assert.True(robot.HasAttackToken);
            Assert.Equal(progress, robot.AimProgress);
            int steps = StepsToFirstShot(world);
            Assert.Empty(world.Of(RobotEventKind.AimStarted));
            float wait = MathF.Max((1f - progress) * SoldierAimSeconds, SoldierCooldownSeconds);
            Assert.InRange(steps, RobotWorld.Steps(wait) - 1, RobotWorld.Steps(wait) + 1);
        }

        [Fact]
        public void A_robot_resumed_while_aiming_without_a_target_advances_without_a_token()
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.Aiming, aim: 0.5f, target: null);

            Assert.Equal(RobotState.Advancing, robot.State);
            Assert.False(robot.HasAttackToken);
        }

        [Theory]
        [InlineData(1, 2)]
        [InlineData(5, 3)]
        public void Resumed_aims_keep_at_most_the_tokens_of_the_threat_level(int threat, int tokens)
        {
            RobotWorld world = World();
            world.Threat = threat;

            Robot[] robots = Enumerable.Range(0, 4).Select(n => Resume(world, RobotState.Aiming, (uint)(n + 1), x: n - 1.5f, aim: 0.5f)).ToArray();

            Assert.Equal(tokens, robots.Count(r => r.HasAttackToken));
            Assert.All(robots, r => Assert.Equal(r.HasAttackToken ? RobotState.Aiming : RobotState.Advancing, r.State));
            Assert.Equal(robots.Take(tokens), robots.Where(r => r.HasAttackToken));
        }

        [Fact]
        public void A_robot_resumed_while_firing_waits_a_full_cooldown_then_a_full_aim()
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.Firing);

            Assert.False(robot.HasAttackToken);
            int toReposition = world.TickUntil(robot, RobotState.Repositioning, 10f);
            Assert.Equal(SoldierCooldownSeconds, toReposition * RobotWorld.Dt, 1);
            Assert.True(StepsToFirstShot(world) + toReposition >= RobotWorld.Steps(SoldierCooldownSeconds + SoldierAimSeconds));
        }

        [Fact]
        public void A_ground_robot_resumed_while_repositioning_moves_2_m_away_then_advances()
        {
            RobotWorld world = World();

            Robot robot = Resume(world, RobotState.Repositioning);
            world.TickUntil(robot, RobotState.Advancing, 10f);

            Assert.True(Vector3.Distance(robot.Position, new Vector3(0f, 0f, 6f)) >= 2f - 0.05f);
            Assert.Empty(world.Of(RobotEventKind.Fired));
        }

        [Fact]
        public void A_scout_resumed_while_repositioning_counts_a_full_cooldown()
        {
            RobotWorld world = World();

            Resume(world, RobotState.Repositioning, type: RobotType.Scout);

            Assert.True(StepsToFirstShot(world) >= RobotWorld.Steps(ScoutCooldownSeconds + ScoutAimSeconds));
        }

        /// <summary>
        /// Décision de l'orchestrateur (#23) : le serveur garde la cadence de chaque robot, pas l'instantané. Un robot
        /// repris se comporte comme s'il venait de tirer : aucun tir avant l'intervalle complet de robots.json
        /// (<c>shot_cooldown_s</c>), en plus de la règle de visée. Hors Visée, il lui faut encore un temps de visée
        /// complet après cet intervalle ; en Visée, il garde sa visée et ne tire qu'au bout de l'intervalle.
        /// </summary>
        [Theory]
        [InlineData(RobotType.Soldier, RobotState.Arriving)]
        [InlineData(RobotType.Soldier, RobotState.Advancing)]
        [InlineData(RobotType.Soldier, RobotState.InCover)]
        [InlineData(RobotType.Soldier, RobotState.Aiming)]
        [InlineData(RobotType.Soldier, RobotState.Firing)]
        [InlineData(RobotType.Soldier, RobotState.Repositioning)]
        [InlineData(RobotType.Scout, RobotState.Advancing)]
        [InlineData(RobotType.Scout, RobotState.Aiming)]
        [InlineData(RobotType.Brute, RobotState.Advancing)]
        [InlineData(RobotType.Brute, RobotState.Aiming)]
        [InlineData(RobotType.Marksman, RobotState.Advancing)]
        [InlineData(RobotType.Marksman, RobotState.Aiming)]
        public void A_resumed_robot_waits_a_full_cooldown_as_if_it_had_just_fired(RobotType type, RobotState state)
        {
            RobotWorld world = World();
            RobotConfig config = RobotWorld.Config[type];
            int shots = 0;
            world.AfterTick = () => shots += world.Of(RobotEventKind.Fired).Count;

            Robot robot = Resume(world, state, type: type, aim: 0.95f);
            bool aiming = robot.State == RobotState.Aiming;
            float earliest = config.ShotCooldownSeconds + (aiming ? 0f : config.AimTimeSeconds);
            world.Tick(RobotWorld.Steps(earliest) - 1);

            Assert.Equal(0, shots);
            if (aiming)
            {
                // La visée continue jusqu'au tir, sans repartir de zéro.
                Assert.Equal(RobotState.Aiming, robot.State);
                Assert.Empty(world.Of(RobotEventKind.AimStarted));
                Assert.InRange(world.TickUntil(() => shots > 0, 1f), 0, 2);
            }
        }

        [Fact]
        public void Health_is_capped_to_the_type_and_a_destroyed_robot_is_refused()
        {
            RobotWorld world = World();

            Assert.Equal(SoldierHealth, Resume(world, RobotState.Advancing, health: 1000).Health);
            Assert.Throws<ArgumentException>(() => Resume(world, RobotState.Destroyed, id: 2));
            Assert.Throws<ArgumentException>(() => Resume(world, RobotState.Advancing, id: 3, health: 0));
            Assert.Throws<ArgumentException>(() => Resume(world, RobotState.Advancing, id: 1));
            Assert.Single(world.System.Robots);
        }
    }
}
