using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Text;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Game.Core.Tests.Robots
{
    /// <summary>Scénarios complets : couverture réelle dans le salon, pauses entre tirs, jetons
    /// dans la rue, déterminisme et coût d'un pas.</summary>
    public class RobotScenarioTests
    {
        private static readonly RobotType[] Squad =
        {
            RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman,
            RobotType.Soldier, RobotType.Scout, RobotType.Soldier, RobotType.Brute,
            RobotType.Scout, RobotType.Soldier, RobotType.Marksman, RobotType.Soldier,
        };

        private readonly ITestOutputHelper _output;

        public RobotScenarioTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>Rue de la spec, joueur au milieu, robots répartis aux deux bouts.</summary>
        private static RobotWorld Street(int robots, ulong seed)
        {
            RobotWorld world = new RobotWorld(FakeWorldGeometry.Street(), seed).Player("p1", 0f, 0f);
            for (int n = 0; n < robots; n++)
            {
                world.Spawn(Squad[n], -1.5f + (n % 4), n % 2 == 0 ? 9f + (n * 0.2f) : -9f - (n * 0.2f));
            }

            return world;
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void Shot_is_blocked_when_the_player_is_behind_the_bookshelf_and_hits_in_the_open(bool hides, bool lineClear)
        {
            RobotWorld world = new RobotWorld(FakeWorldGeometry.LivingRoom()).Player("p1", -1.9f, 0f);
            Robot brute = world.Arrived(RobotType.Brute, -1.9f, -1.9f);
            world.TickUntil(brute, RobotState.Aiming);
            world.Tick(20);

            // Le joueur passe derrière la bibliothèque (z de 0,8 à 1,2) dans le dernier dixième de seconde de la visée.
            if (hides)
            {
                world.Player("p1", -1.9f, 1.9f);
            }

            world.TickUntil(brute, RobotState.Firing);

            RobotEvent fired = Assert.Single(world.Of(RobotEventKind.Fired));
            Assert.Equal(lineClear, fired.LineClear);
            Assert.Equal(lineClear, fired.Hits);
            Assert.True(fired.InRange);
            Assert.Equal(30, fired.Amount);
        }

        // Annexe A, tableau « Robots » : pause entre deux tirs (entre deux rafales pour le Soldat).
        [Theory]
        [InlineData(RobotType.Scout, 5f, 2.5f, 1)]
        [InlineData(RobotType.Soldier, 6f, 3.0f, -1)]
        [InlineData(RobotType.Brute, 4f, 2.0f, 1)]
        [InlineData(RobotType.Marksman, 10f, 5.0f, 2)]
        public void A_pause_between_two_shots(RobotType type, float distance, float pauseSeconds, int extraSteps)
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f);
            Robot robot = world.Arrived(type, 0f, distance);
            int shots = RobotWorld.Config[type].ShotsPerBurst;
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == shots);

            int steps = world.TickUntil(() => world.Of(RobotEventKind.AimStarted).Count == 2);

            // La visée reprend dès la pause finie, plus le ou les pas de transition ; le Soldat
            // doit d'abord marcher jusqu'à son nouveau poste.
            if (extraSteps >= 0)
            {
                Assert.Equal(RobotWorld.Steps(pauseSeconds) + extraSteps, steps);
            }
            else
            {
                Assert.True(steps > RobotWorld.Steps(pauseSeconds));
            }
        }

        [Theory]
        [InlineData(2, 2)]
        [InlineData(5, 3)]
        public void Attack_tokens_hold_at_every_step_with_six_robots_in_the_street(int threat, int limit)
        {
            RobotWorld world = Street(6, seed: 3);
            world.Threat = threat;
            int max = 0;
            world.AfterTick = () =>
            {
                int aiming = world.System.Robots.Count(r => r.State == RobotState.Aiming);
                Assert.True(aiming <= limit);
                Assert.All(world.System.Robots, r => Assert.True(r.State != RobotState.Aiming || r.HasAttackToken));
                max = Math.Max(max, aiming);
            };

            world.Tick(RobotWorld.Steps(60f));

            Assert.Equal(limit, max);
            Assert.Equal(6, world.Of(RobotEventKind.Fired).Select(e => e.RobotId).Distinct().Count());
        }

        [Fact]
        public void No_robot_ever_aims_from_beyond_12_m_nor_walks_through_an_obstacle()
        {
            RobotWorld world = Street(12, seed: 5);
            world.AfterTick = () =>
            {
                foreach (Robot robot in world.System.Robots)
                {
                    Assert.False(world.Geometry.IsOccupied(robot.Position + new Vector3(0f, 0.3f, 0f)));
                    Assert.True(robot.State != RobotState.Aiming || new Vector2(robot.Position.X, robot.Position.Z).Length() <= 12f);
                }
            };

            world.Tick(RobotWorld.Steps(60f));

            Assert.True(world.Of(RobotEventKind.Fired).Count > 50);
        }

        private static string Run(ulong seed)
        {
            RobotWorld world = Street(8, seed);
            var trace = new StringBuilder();
            int seen = 0;
            world.AfterTick = () =>
            {
                // Le joueur marche, tire sur le robot 2 toutes les secondes : mêmes entrées à chaque exécution.
                world.Player("p1", MathF.Sin(world.Ticks * 0.01f) * 2f, MathF.Cos(world.Ticks * 0.013f) * 3f);
                if (world.Ticks % 30 == 0)
                {
                    world.System.ApplyDamage(2, 9, "p1");
                }

                for (; seen < world.Events.Count; seen++)
                {
                    trace.Append(world.Ticks).Append(' ').Append(world.Events[seen].ToString()).Append('\n');
                }

                foreach (Robot robot in world.System.Robots)
                {
                    Vector3 p = robot.Position;
                    trace.Append(robot.Id).Append(':').Append((int)robot.State)
                        .Append(BitConverter.SingleToInt32Bits(p.X)).Append(',')
                        .Append(BitConverter.SingleToInt32Bits(p.Y)).Append(',')
                        .Append(BitConverter.SingleToInt32Bits(p.Z)).Append(';');
                }

                trace.Append('\n');
            };
            world.Tick(RobotWorld.Steps(60f));
            Assert.Contains(world.Events, e => e.Kind == RobotEventKind.Destroyed);
            Assert.True(world.Of(RobotEventKind.Fired).Count > 30);
            return trace.ToString();
        }

        [Fact]
        public void Same_seed_and_inputs_give_the_same_events_and_positions_step_by_step_over_60_s()
        {
            string first = Run(42);

            Assert.Equal(first, Run(42));
            Assert.NotEqual(first, Run(43));
        }

        /// <summary>Indicatif, non bloquant : le temps moyen d'un pas est écrit dans la sortie du test.</summary>
        [Fact]
        public void Performance_average_tick_with_12_robots_in_the_street_is_reported()
        {
            RobotWorld world = Street(12, seed: 1);
            world.Tick(RobotWorld.Steps(10f));
            int steps = RobotWorld.Steps(60f);
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();

            world.Tick(steps);

            watch.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            _output.WriteLine(
                $"12 robots, Street(), {steps} pas : {watch.Elapsed.TotalMilliseconds * 1000.0 / steps:F1} µs par Tick en moyenne, {allocated / steps} octets alloués par pas.");
            Assert.True(world.Of(RobotEventKind.Fired).Count > 0);
        }
    }
}
