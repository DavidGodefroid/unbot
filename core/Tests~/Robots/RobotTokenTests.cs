using System.Collections.Generic;
using System.Linq;
using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe A : jetons d'attaque et interruption de la visée.</summary>
    public class RobotTokenTests
    {
        /// <summary>Des Brutes en ligne à 3 m devant chaque joueur : toutes à portée, ligne dégagée.</summary>
        private static RobotWorld BrutesAround(int perPlayer, params (string Id, float X)[] players)
        {
            var world = new RobotWorld();
            foreach ((string id, float x) in players)
            {
                world.Player(id, x, 0f);
                for (int n = 0; n < perPlayer; n++)
                {
                    world.Spawn(RobotType.Brute, x + ((n - ((perPlayer - 1) / 2f)) * 0.9f), 3f);
                }
            }

            return world;
        }

        /// <summary>Simule et rend le plus grand nombre de jetons tenus en même temps contre ce
        /// joueur (contre tous si <c>null</c>) ; un robot en Visée tient toujours un jeton.</summary>
        private static int MaxTokens(RobotWorld world, string? playerId, float seconds)
        {
            int max = 0;
            world.AfterTick = () =>
            {
                var robots = world.System.Robots.Where(r => playerId == null || r.TargetPlayerId == playerId).ToList();
                Assert.All(robots, r => Assert.True(r.State != RobotState.Aiming || r.HasAttackToken));
                max = System.Math.Max(max, robots.Count(r => r.HasAttackToken));
            };
            world.Tick(RobotWorld.Steps(seconds));
            return max;
        }

        [Theory]
        [InlineData(1, 2)]
        [InlineData(3, 2)]
        [InlineData(4, 3)]
        [InlineData(5, 3)]
        public void At_most_2_robots_aim_at_once_and_3_when_the_threat_is_4_or_5(int threat, int limit)
        {
            RobotWorld world = BrutesAround(6, ("p1", 0f));
            world.Threat = threat;

            Assert.Equal(limit, MaxTokens(world, null, 30f));
            Assert.Equal(6, world.Of(RobotEventKind.Fired).Select(e => e.RobotId).Distinct().Count());
        }

        [Fact]
        public void In_a_squad_the_limit_applies_per_targeted_player()
        {
            RobotWorld world = BrutesAround(3, ("p1", 0f), ("p2", 20f));

            Assert.Equal(2, MaxTokens(world, "p1", 10f));
            Assert.Equal(2, MaxTokens(world, "p2", 10f));
            Assert.Equal(4, MaxTokens(world, null, 10f));
            Assert.All(world.Of(RobotEventKind.Fired), shot => Assert.Equal(shot.RobotId <= 3 ? "p1" : "p2", shot.PlayerId));
        }

        [Fact]
        public void Tokens_go_to_the_longest_waiting_robot_then_to_the_lowest_id()
        {
            RobotWorld world = BrutesAround(9, ("p1", 0f));

            world.TickUntil(() => world.Of(RobotEventKind.AimStarted).Count >= 10);

            // 1 et 2 d'abord (tous attendent depuis le même pas), puis chacun à son tour. Quand 7
            // et 8 ont tiré, 9 attend depuis le début et passe avant 1 et 2, prêts depuis peu.
            Assert.Equal(
                new uint[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 1 },
                world.Of(RobotEventKind.AimStarted).Take(10).Select(e => e.RobotId));
        }

        [Fact]
        public void Aiming_robot_that_loses_30_percent_of_its_max_health_is_interrupted_0_5_s_and_aims_again_from_zero()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0f, 6f);
            world.TickUntil(soldier, RobotState.Aiming);
            world.Tick(20);

            world.System.ApplyDamage(soldier.Id, 29, "p1");
            Assert.Equal(RobotState.Aiming, soldier.State);
            world.System.ApplyDamage(soldier.Id, 1, "p1");

            // Annexe B : interrompu, il rend son jeton et passe en Repositionnement.
            Assert.Equal(RobotState.Repositioning, soldier.State);
            Assert.False(soldier.HasAttackToken);
            Assert.Equal(RobotAimInterruption.Damage, Assert.Single(world.Of(RobotEventKind.AimInterrupted)).Reason);
            var frozenAt = soldier.Position;
            world.Tick(15);
            Assert.Equal(RobotState.Repositioning, soldier.State);
            Assert.Equal(frozenAt, soldier.Position);

            world.TickUntil(soldier, RobotState.Aiming);
            Assert.Equal(0f, soldier.AimProgress);
            Assert.Equal(30, world.TickUntil(soldier, RobotState.Firing));
        }

        [Fact]
        public void Damage_taken_before_the_aim_does_not_count_towards_the_interruption()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0f, 6f);
            world.System.ApplyDamage(soldier.Id, 25, "p1");
            world.TickUntil(soldier, RobotState.Aiming);

            world.System.ApplyDamage(soldier.Id, 25, "p1");

            Assert.Equal(RobotState.Aiming, soldier.State);
            Assert.Equal(30, world.TickUntil(soldier, RobotState.Firing));
        }

        [Fact]
        public void Brute_is_never_interrupted()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f);
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.TickUntil(brute, RobotState.Aiming);

            world.System.ApplyDamage(brute.Id, 249, "p1");

            Assert.Equal(RobotState.Aiming, brute.State);
            Assert.Equal(24, world.TickUntil(brute, RobotState.Firing));
            Assert.Empty(world.Of(RobotEventKind.AimInterrupted));
        }

        [Fact]
        public void Destroyed_robot_frees_its_token_at_once()
        {
            RobotWorld world = BrutesAround(6, ("p1", 0f));
            world.TickUntil(() => world.System.Robots.Count(r => r.State == RobotState.Aiming) == 2);
            List<Robot> aiming = world.System.Robots.Where(r => r.State == RobotState.Aiming).ToList();

            world.System.ApplyDamage(aiming[0].Id, 250, "p1");
            world.Tick();

            Assert.False(aiming[0].HasAttackToken);
            Assert.Equal(2, world.System.Robots.Count(r => r.State == RobotState.Aiming));
        }

        // Annexe A : 30 % de la vie maximale. Seule la Brute n'est jamais interrompue.
        [Theory]
        [InlineData(RobotType.Scout, 5f, 12)]
        [InlineData(RobotType.Soldier, 6f, 30)]
        [InlineData(RobotType.Marksman, 10f, 24)]
        public void Every_type_but_the_Brute_is_interrupted_at_30_percent_of_its_max_health(RobotType type, float distance, int threshold)
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f);
            Robot robot = world.Arrived(type, 0f, distance);
            world.TickUntil(robot, RobotState.Aiming);

            world.System.ApplyDamage(robot.Id, threshold - 1, "p1");
            Assert.Equal(RobotState.Aiming, robot.State);

            world.System.ApplyDamage(robot.Id, 1, "p1");
            Assert.Equal(RobotState.Repositioning, robot.State);
            Assert.Equal(RobotAimInterruption.Damage, Assert.Single(world.Of(RobotEventKind.AimInterrupted)).Reason);
        }
    }
}
