using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B : Mise à couvert, et la puce « point de couverture ».</summary>
    public class RobotCoverTests
    {
        private static readonly Vector3 CoverPoint = new Vector3(0.1f, 0f, 5.5f);

        /// <summary>Sol de 12 × 16 m, joueur en (0,1 ; 0,1), caisse de 2 m de haut devant lui à
        /// z = 5 : un robot placé en (0,1 ; 8,1) a un point de couverture à 2,6 m, en (0,1 ; 5,5).</summary>
        private static RobotWorld Crate()
        {
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, 5f), new Vector3(0.4f, 2f, 5.4f));
            return new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
        }

        // Annexe A, tableau « Robots » : utilise les couvertures.
        [Theory]
        [InlineData(RobotType.Soldier, true)]
        [InlineData(RobotType.Marksman, true)]
        [InlineData(RobotType.Brute, false)]
        public void Advancing_with_a_cover_point_within_4_m_enters_InCover_if_its_type_uses_cover(RobotType type, bool usesCover)
        {
            RobotWorld world = Crate();
            Robot robot = world.Arrived(type, 0.1f, 8.1f);
            var states = new HashSet<RobotState>();
            world.AfterTick = () => states.Add(robot.State);

            world.Tick();
            Assert.Equal(usesCover ? RobotState.InCover : RobotState.Advancing, robot.State);

            world.Tick(RobotWorld.Steps(30f));
            Assert.Equal(usesCover, states.Contains(RobotState.InCover));
            Assert.NotEmpty(world.Of(RobotEventKind.Fired));
        }

        [Fact]
        public void Advancing_with_no_cover_point_within_4_m_enters_Aiming_instead()
        {
            RobotWorld world = Crate();
            Robot soldier = world.Arrived(RobotType.Soldier, 5.1f, 3.1f);

            world.Tick();

            Assert.Equal(RobotState.Aiming, soldier.State);
        }

        [Fact]
        public void InCover_joins_the_point_and_waits_there_hidden_from_the_player_until_it_gets_a_token()
        {
            RobotWorld world = Crate();
            for (int n = 0; n < 8; n++)
            {
                world.Spawn(RobotType.Brute, n - 3.4f, -2.9f);
            }

            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            world.TickUntil(() => soldier.Position == CoverPoint);
            int waited = world.TickUntil(() => soldier.HasAttackToken);

            // Huit Brutes se disputent les deux jetons : le Soldat attend son tour, immobile.
            Assert.True(waited > 0);
            Assert.Equal(RobotState.InCover, soldier.State);
            Assert.Equal(CoverPoint, soldier.Position);

            // Point de couverture : case de sol libre, voisine d'un obstacle, ligne coupée à 1 m de haut.
            Assert.True(world.Geometry.IsWalkable(CoverPoint));
            Assert.True(world.Geometry.IsOccupied(CoverPoint + new Vector3(0f, 1f, -0.1f)));
            Assert.False(world.Geometry.IsLineClear(CoverPoint + new Vector3(0f, 1f, 0f), world.Players[0].CameraPosition));
        }

        [Fact]
        public void InCover_with_a_token_steps_0_6_m_sideways_then_enters_Aiming()
        {
            RobotWorld world = Crate();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);

            world.TickUntil(() => soldier.HasAttackToken);
            Assert.Equal(RobotState.InCover, soldier.State);
            Assert.Equal(CoverPoint, soldier.Position);
            Assert.Empty(world.Of(RobotEventKind.AimStarted));

            // 0,6 m à 1,4 m/s : la Visée commence au 13e pas.
            Assert.Equal(13, world.TickUntil(soldier, RobotState.Aiming));
            Assert.Equal(0.6f, Vector3.Distance(CoverPoint, soldier.Position), 4);
            Assert.Equal(CoverPoint.Z, soldier.Position.Z, 4);
            Assert.True(world.LineClear(soldier, "p1"));

            world.TickUntil(soldier, RobotState.Firing);
            Assert.True(world.Of(RobotEventKind.Fired)[0].Hits);
        }

        [Fact]
        public void InCover_steps_out_on_the_side_where_the_line_is_clear()
        {
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 10f);
            geometry.AddBox(new Vector3(-0.2f, 0f, 5f), new Vector3(1.2f, 2f, 5.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);

            world.TickUntil(soldier, RobotState.Aiming);

            Assert.Equal(-0.5f, soldier.Position.X, 4);
            Assert.True(world.LineClear(soldier, "p1"));
        }

        [Fact]
        public void InCover_with_no_room_on_either_side_aims_from_its_point()
        {
            // Couloir d'une case de large derrière la caisse : le robot y est déjà caché et adossé.
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, 5f), new Vector3(1f, 2f, 5.4f));
            geometry.AddBox(new Vector3(-1f, 0f, 5.4f), new Vector3(0f, 0.6f, 9f));
            geometry.AddBox(new Vector3(0.2f, 0f, 5.4f), new Vector3(1f, 0.6f, 9f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);

            world.Tick();
            Assert.Equal(RobotState.InCover, soldier.State);
            world.Tick();

            Assert.Equal(RobotState.Aiming, soldier.State);
            Assert.Equal(new Vector3(0.1f, 0f, 8.1f), soldier.Position);
        }

        [Fact]
        public void InCover_goes_back_to_Advancing_when_its_target_leaves_the_12_m_engagement_range()
        {
            RobotWorld world = Crate();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            world.Tick(10);
            Assert.Equal(RobotState.InCover, soldier.State);

            world.Player("p1", 0.1f, -7.9f);
            world.TickUntil(() => soldier.State != RobotState.InCover);

            Assert.Equal(RobotState.Advancing, soldier.State);
            Assert.Equal(CoverPoint, soldier.Position);
            Assert.Empty(world.Of(RobotEventKind.AimStarted));
        }

        [Fact]
        public void Cover_farther_than_12_m_from_the_target_is_not_used()
        {
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 24f);
            geometry.AddBox(new Vector3(-1f, 0f, 15f), new Vector3(0.4f, 2f, 15.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot soldier = world.Arrived(RobotType.Soldier, 3.1f, 17.1f);
            world.AfterTick = () => Assert.NotEqual(RobotState.InCover, soldier.State);

            world.TickUntil(soldier, RobotState.Aiming);

            Assert.True(Vector3.Distance(soldier.Position, new Vector3(0.1f, 0f, 0.1f)) <= 12f);
        }

        [Fact]
        public void A_robot_in_cover_that_changes_target_leaves_its_cover()
        {
            RobotWorld world = Crate().Player("p2", 0.1f, -7.9f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            world.Tick(10);
            Assert.Equal(RobotState.InCover, soldier.State);

            world.Player("p1", 0.1f, 0.1f, standing: false);
            world.Tick();

            Assert.Equal("p2", soldier.TargetPlayerId);
            Assert.Equal(RobotState.Advancing, soldier.State);
        }
    }
}
