using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B : Avance vers Visée, Visée, Tir. Section 2 : dégâts et temps de visée.</summary>
    public class RobotAimingTests
    {
        private static RobotWorld Open()
        {
            return new RobotWorld().Player("p1", 0f, 0f);
        }

        /// <summary>Monde fermé par un mur sur toute la largeur, entre le joueur et z = 3.</summary>
        private static RobotWorld Walled()
        {
            var geometry = new FakeWorldGeometry(-3f, -3f, 3f, 12f);
            geometry.AddBox(new Vector3(-3f, 0f, 2f), new Vector3(3f, 2.5f, 2.4f));
            return new RobotWorld(geometry).Player("p1", 0f, 0f);
        }

        [Fact]
        public void Advancing_with_a_token_a_clear_line_and_the_right_distance_enters_Aiming()
        {
            RobotWorld world = Open();
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.Events.Clear();

            world.Tick();

            Assert.Equal(RobotState.Aiming, brute.State);
            Assert.True(brute.HasAttackToken);
            Assert.Equal("p1", brute.TargetPlayerId);
            RobotEvent started = Assert.Single(world.Events);
            Assert.Equal(RobotEventKind.AimStarted, started.Kind);
            Assert.Equal("p1", started.PlayerId);
        }

        [Fact]
        public void Advancing_without_a_clear_line_does_not_enter_Aiming()
        {
            RobotWorld world = Walled();
            Robot brute = world.Arrived(RobotType.Brute, 0f, 5f);

            world.Tick(RobotWorld.Steps(10f));

            Assert.Equal(RobotState.Advancing, brute.State);
            Assert.Empty(world.Of(RobotEventKind.AimStarted));
        }

        [Fact]
        public void Aiming_stands_still_and_enters_Firing_when_the_aim_time_has_elapsed()
        {
            RobotWorld world = Open();
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.TickUntil(brute, RobotState.Aiming);
            Vector3 post = brute.Position;

            world.Tick(23);
            Assert.Equal(RobotState.Aiming, brute.State);
            Assert.InRange(brute.AimProgress, 0.95f, 0.97f);
            Assert.Empty(world.Of(RobotEventKind.Fired));

            world.Tick();
            Assert.Equal(RobotState.Firing, brute.State);
            Assert.Equal(post, brute.Position);
            Assert.Equal(System.MathF.PI, System.MathF.Abs(brute.Yaw), 3);
            RobotEvent fired = Assert.Single(world.Of(RobotEventKind.Fired));
            Assert.Equal(new Vector3(0f, 1.2f, 4f), fired.Muzzle);
            Assert.True(fired.LineClear && fired.InRange && fired.Hits);
            Assert.Equal(1u, fired.ShotSeq);
        }

        [Fact]
        public void Aiming_with_the_line_cut_for_more_than_0_5_s_returns_its_token_and_enters_Repositioning()
        {
            RobotWorld world = Open();
            Robot marksman = world.Arrived(RobotType.Marksman, 0f, 8f);
            world.TickUntil(marksman, RobotState.Aiming);
            world.Geometry.AddBox(new Vector3(-1f, 0f, 3f), new Vector3(1f, 2.5f, 3.4f));

            world.Tick(15);
            Assert.Equal(RobotState.Aiming, marksman.State);

            world.Tick();
            Assert.Equal(RobotState.Repositioning, marksman.State);
            Assert.False(marksman.HasAttackToken);
            Assert.Equal(RobotAimInterruption.LineCut, Assert.Single(world.Of(RobotEventKind.AimInterrupted)).Reason);
            Assert.Empty(world.Of(RobotEventKind.Fired));
        }

        [Fact]
        public void Aiming_with_the_line_cut_for_0_5_s_or_less_keeps_aiming_and_fires_on_time()
        {
            RobotWorld world = Open();
            Robot marksman = world.Arrived(RobotType.Marksman, 0f, 8f);
            world.TickUntil(marksman, RobotState.Aiming);
            int box = world.Geometry.AddBox(new Vector3(-1f, 0f, 3f), new Vector3(1f, 2.5f, 3.4f));

            world.Tick(15);
            world.Geometry.RemoveBox(box);
            world.Tick(45);

            Assert.Equal(RobotState.Firing, marksman.State);
            Assert.Empty(world.Of(RobotEventKind.AimInterrupted));
            Assert.True(Assert.Single(world.Of(RobotEventKind.Fired)).LineClear);
        }

        [Fact]
        public void Firing_returns_the_token_waits_the_shot_cooldown_then_enters_Repositioning()
        {
            RobotWorld world = Open();
            Robot marksman = world.Arrived(RobotType.Marksman, 0f, 8f);
            world.TickUntil(marksman, RobotState.Firing);
            Assert.False(marksman.HasAttackToken);

            world.Tick(149);
            Assert.Equal(RobotState.Firing, marksman.State);

            world.Tick();
            Assert.Equal(RobotState.Repositioning, marksman.State);
            Assert.Single(world.Of(RobotEventKind.Fired));
        }

        // Section 2, tableau « Robots » : dégâts par tir, balles par rafale, temps de visée.
        [Theory]
        [InlineData(RobotType.Scout, 5f, 8, 1, 1.2f)]
        [InlineData(RobotType.Soldier, 6f, 6, 3, 1.0f)]
        [InlineData(RobotType.Brute, 4f, 30, 1, 0.8f)]
        [InlineData(RobotType.Marksman, 10f, 45, 1, 2.0f)]
        public void S2_damage_per_shot_burst_and_aim_time(RobotType type, float distance, int damage, int shots, float aimSeconds)
        {
            RobotWorld world = Open();
            Robot robot = world.Arrived(type, 0f, distance);
            world.TickUntil(robot, RobotState.Aiming);

            int aimSteps = world.TickUntil(() => world.Of(RobotEventKind.Fired).Count > 0);
            world.Tick(RobotWorld.Steps(1f));

            Assert.Equal(RobotWorld.Steps(aimSeconds), aimSteps);
            List<RobotEvent> fired = world.Of(RobotEventKind.Fired);
            Assert.Equal(shots, fired.Count);
            Assert.All(fired, shot => Assert.Equal(damage, shot.Amount));
            Assert.All(fired, shot => Assert.True(shot.Hits));
            Assert.Equal(Enumerable.Range(1, shots).Select(n => (uint)n), fired.Select(shot => shot.ShotSeq));
        }

        [Fact]
        public void Soldier_burst_spaces_its_3_bullets_by_the_burst_interval_and_holds_the_token_until_the_last()
        {
            RobotWorld world = Open();
            Robot soldier = world.Arrived(RobotType.Soldier, 0f, 6f);
            var shotTicks = new List<int>();
            var tokenAtShot = new List<bool>();
            int seen = 0;
            world.AfterTick = () =>
            {
                for (; seen < world.Events.Count; seen++)
                {
                    if (world.Events[seen].Kind == RobotEventKind.Fired)
                    {
                        shotTicks.Add(world.Ticks);
                        tokenAtShot.Add(soldier.HasAttackToken);
                    }
                }
            };

            world.TickUntil(() => shotTicks.Count == 3);

            // 0,15 s entre deux balles : 4 ou 5 pas de 1/30 s, 9 pas pour la rafale.
            Assert.InRange(shotTicks[1] - shotTicks[0], 4, 5);
            Assert.Equal(9, shotTicks[2] - shotTicks[0]);
            Assert.True(tokenAtShot[0] && tokenAtShot[1] && !tokenAtShot[2]);
        }

        [Fact]
        public void Without_a_standing_player_no_robot_aims_and_an_aiming_robot_gives_up()
        {
            RobotWorld world = Open();
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.TickUntil(brute, RobotState.Aiming);

            world.Player("p1", 0f, 0f, standing: false);
            world.Tick(RobotWorld.Steps(5f));

            Assert.Equal(RobotState.Advancing, brute.State);
            Assert.Null(brute.TargetPlayerId);
            Assert.False(brute.HasAttackToken);
            Assert.Single(world.Of(RobotEventKind.AimStarted));
            Assert.Equal(RobotAimInterruption.TargetLost, Assert.Single(world.Of(RobotEventKind.AimInterrupted)).Reason);
            Assert.Empty(world.Of(RobotEventKind.Fired));
        }

        // Section 2 : fusil à pompe de la Brute, portée 6 m, mesurée du canon à la caméra.
        [Theory]
        [InlineData(5.9f, true)]
        [InlineData(6.1f, false)]
        public void Brute_shot_only_hits_within_its_6_m_weapon_range(float distance, bool inRange)
        {
            // Caméra à la hauteur du canon (1,2 m) : la distance au sol est la distance du tir.
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f, y: 1.2f);
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.TickUntil(brute, RobotState.Aiming);
            world.Tick(20);
            world.Player("p1", 0f, 4f - distance, y: 1.2f);

            world.TickUntil(brute, RobotState.Firing);

            RobotEvent fired = Assert.Single(world.Of(RobotEventKind.Fired));
            Assert.True(fired.LineClear);
            Assert.Equal(inRange, fired.InRange);
            Assert.Equal(inRange, fired.Hits);
        }

        // Section 11 : engagement à 12 m au plus, vérifié pendant toute la visée.
        [Theory]
        [InlineData(11.9f, false)]
        [InlineData(12.1f, true)]
        public void Aiming_is_abandoned_when_the_target_leaves_the_12_m_engagement_range(float distance, bool abandoned)
        {
            RobotWorld world = Open();
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.TickUntil(brute, RobotState.Aiming);

            world.Player("p1", 0f, 4f - distance);
            world.Tick();

            Assert.Equal(abandoned ? RobotState.Advancing : RobotState.Aiming, brute.State);
            Assert.Equal(!abandoned, brute.HasAttackToken);
            Assert.Equal(abandoned ? 1 : 0, world.Of(RobotEventKind.AimInterrupted).Count(e => e.Reason == RobotAimInterruption.OutOfRange));
        }

        [Fact]
        public void A_burst_stops_when_the_target_leaves_the_engagement_range()
        {
            RobotWorld world = Open();
            Robot soldier = world.Arrived(RobotType.Soldier, 0f, 6f);
            world.TickUntil(soldier, RobotState.Firing);

            world.Player("p1", 0f, -6.1f);
            world.Tick(RobotWorld.Steps(1f));

            Assert.Single(world.Of(RobotEventKind.Fired));
            Assert.False(soldier.HasAttackToken);
            Assert.Equal(RobotState.Firing, soldier.State);
        }
    }
}
