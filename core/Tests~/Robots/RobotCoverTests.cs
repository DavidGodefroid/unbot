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

            // Caché : ni son canon ni le point à 1 m au-dessus de ses pieds ne voient la caméra.
            Assert.False(world.LineClear(soldier, "p1"));
            Assert.False(world.Geometry.IsLineClear(soldier.Position + new Vector3(0f, 1f, 0f), world.Players[0].CameraPosition));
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

        /// <summary>Amène le Soldat à son point de couverture et l'y fait attendre, pause entre deux
        /// tirs en cours : le test peut alors changer le décor avant qu'il demande son jeton.</summary>
        private static Robot WaitingInCover(RobotWorld world)
        {
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            soldier.Cooldown = 60f;
            world.TickUntil(() => soldier.State == RobotState.InCover && soldier.Position == CoverPoint);
            world.Tick();
            Assert.False(soldier.HasAttackToken);
            return soldier;
        }

        [Fact]
        public void InCover_with_no_room_on_either_side_aims_from_its_point()
        {
            // Deux meubles bas apparus de part et d'autre du robot pendant son attente : plus de pas de côté possible.
            RobotWorld world = Crate();
            Robot soldier = WaitingInCover(world);
            world.Geometry.AddBox(new Vector3(-1f, 0f, 5.4f), new Vector3(0f, 0.6f, 6f));
            world.Geometry.AddBox(new Vector3(0.2f, 0f, 5.4f), new Vector3(1f, 0.6f, 6f));
            soldier.Cooldown = 0f;

            world.Tick();

            Assert.Equal(RobotState.Aiming, soldier.State);
            Assert.Equal(CoverPoint, soldier.Position);
        }

        [Fact]
        public void A_cover_point_with_no_line_of_fire_from_either_side_is_not_used()
        {
            // Couloir d'une case de large derrière la caisse : caché, mais sans pas de côté possible. Avant,
            // le robot s'y mettait à couvert, sortait viser la caisse, perdait sa visée et recommençait.
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, 5f), new Vector3(1f, 2f, 5.4f));
            geometry.AddBox(new Vector3(-1f, 0f, 5.4f), new Vector3(0f, 0.6f, 9f));
            geometry.AddBox(new Vector3(0.2f, 0f, 5.4f), new Vector3(1f, 0.6f, 9f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            var covers = new List<Vector3>();
            geometry.FindCoverPoints(new CoverQuery(soldier.Position, 4f, world.Players[0].CameraPosition, 1f, 64), covers);
            Assert.Contains(new Vector3(0.1f, 0f, 8.1f), covers);
            world.AfterTick = () => Assert.False(
                soldier.State == RobotState.InCover && soldier.Destination.X > 0f && soldier.Destination.X < 0.2f,
                "couverture sans ligne de tir retenue");

            // Il prend une couverture d'où il peut sortir tirer, au bout de la caisse, et tire sans jamais
            // perdre une visée sur un obstacle.
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count > 0, 30f);
            Assert.True(world.Of(RobotEventKind.Fired)[0].LineClear);
            Assert.Empty(world.Of(RobotEventKind.AimInterrupted));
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

        // Annexe B : « un point de couverture est à moins de 4 m ».
        [Theory]
        [InlineData(9.3f, true)]
        [InlineData(9.7f, false)]
        public void Cover_is_taken_at_3_8_m_and_ignored_at_4_2_m(float z, bool taken)
        {
            RobotWorld world = Crate();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, z);

            world.Tick();

            Assert.Equal(taken ? RobotState.InCover : RobotState.Advancing, soldier.State);
        }

        // Annexe B : « la ligne vers le joueur est coupée à 1 m de haut ».
        [Theory]
        [InlineData(1.1f, true)]
        [InlineData(0.9f, false)]
        public void Cover_must_cut_the_line_1_m_above_the_ground(float obstacleHeight, bool isCover)
        {
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, 5f), new Vector3(1f, obstacleHeight, 5.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f, y: 1f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);

            world.Tick();

            Assert.Equal(isCover ? RobotState.InCover : RobotState.Aiming, soldier.State);
        }

        [Fact]
        public void Stepping_out_never_crosses_an_obstacle()
        {
            // Une cloison d'une case d'épaisseur apparaît à gauche du robot en attente : le point d'arrivée
            // du pas de côté gauche (0,7 ; 5,5) est libre, mais la cloison est sur le trajet.
            RobotWorld world = Crate();
            Robot soldier = WaitingInCover(world);
            world.Geometry.AddBox(new Vector3(0.42f, 0f, 5.42f), new Vector3(0.58f, 2f, 6f));
            world.AfterTick = () => Assert.True(world.Geometry.IsWalkable(soldier.Position));
            soldier.Cooldown = 0f;

            world.TickUntil(soldier, RobotState.Aiming);

            // Il sort à droite, seul côté praticable, même sans ligne dégagée.
            Assert.True(world.Geometry.IsWalkable(new Vector3(0.7f, 0f, 5.5f)));
            Assert.Equal(-0.5f, soldier.Position.X, 2);
            Assert.Equal(5.5f, soldier.Position.Z, 2);
        }

        [Fact]
        public void Marksman_reaches_the_largest_distance_before_its_first_shot_and_fires_from_the_farthest_cover()
        {
            // Une seule couverture demandée par recherche pour les autres types : le Tireur d'élite les demande toutes.
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 16f);
            geometry.AddBox(new Vector3(-1f, 0f, 11f), new Vector3(0.4f, 2f, 11.4f));
            var world = new RobotWorld(geometry, options: new RobotSystemOptions { CoverCandidates = 1 });
            world.Player("p1", 0.1f, 0.1f);
            Robot marksman = world.Arrived(RobotType.Marksman, 0.1f, 6.1f);
            var states = new List<RobotState>();
            world.AfterTick = () =>
            {
                if (states.Count == 0 || states[states.Count - 1] != marksman.State)
                {
                    states.Add(marksman.State);
                }
            };

            world.TickUntil(marksman, RobotState.Firing, 120f);

            // Parti de 6 m avec une ligne dégagée, il ne vise pas : il rejoint d'abord le cercle de 11,8 m,
            // se cache derrière la caisse au point le plus loin de sa cible, puis sort et tire.
            Assert.Equal(new[] { RobotState.Advancing, RobotState.InCover, RobotState.Aiming, RobotState.Firing }, states);
            Assert.Single(world.Of(RobotEventKind.AimStarted));
            Assert.InRange(Vector3.Distance(marksman.Position, new Vector3(0.1f, 0f, 0.1f)), 11.4f, 12f);
            Assert.Equal(0.6f, Vector3.Distance(marksman.Position, new Vector3(-0.9f, 0f, 11.5f)), 3);
        }
    }
}
