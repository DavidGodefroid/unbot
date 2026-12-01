using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B : Repositionnement et contournement ; Tireur d'élite et Brute.</summary>
    public class RobotRepositionTests
    {
        private static readonly Vector3 Player = new Vector3(0.1f, 0f, 0.1f);

        private static RobotWorld Open()
        {
            return new RobotWorld().Player("p1", Player.X, Player.Z);
        }

        /// <summary>Joueur perché sur une caisse basse (aucun chemin n'y mène), derrière un mur
        /// long de 7 m qui dépasse d'un mètre du côté <paramref name="shortSide"/> (+1 ou -1).</summary>
        private static RobotWorld PerchedBehindWall(float shortSide)
        {
            var geometry = new FakeWorldGeometry(-10f, -10f, 10f, 12f);
            geometry.AddBox(new Vector3(-0.4f, 0f, -0.4f), new Vector3(0.6f, 0.5f, 0.6f));
            geometry.AddBox(new Vector3(shortSide > 0f ? -6f : -1f, 0f, 2f), new Vector3(shortSide > 0f ? 1f : 6f, 2.5f, 2.4f));
            return new RobotWorld(geometry).Player("p1", Player.X, Player.Z);
        }

        [Fact]
        public void Repositioning_picks_a_new_point_at_least_2_m_from_the_old_one_and_enters_Advancing_once_there()
        {
            RobotWorld world = Open();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 6.1f);
            world.TickUntil(soldier, RobotState.Repositioning);
            Vector3 old = soldier.Position;

            world.Tick();
            Vector3 point = soldier.Destination;
            int steps = world.TickUntil(soldier, RobotState.Advancing);

            // Une corde de 2 à 4 m sur le cercle de sa distance de combat actuelle (6 m).
            Assert.InRange(Vector3.Distance(old, point), 2f, 4f);
            Assert.Equal(6f, Vector3.Distance(Player, point), 3);
            Assert.Equal(point, soldier.Position);
            Assert.InRange(steps * RobotWorld.Dt * 1.4f, Vector3.Distance(old, point), Vector3.Distance(old, point) + 0.5f);
        }

        [Fact]
        public void Each_new_firing_post_is_at_least_2_m_from_the_previous_one()
        {
            var geometry = new FakeWorldGeometry(-6f, -6f, 6f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, 5f), new Vector3(0.4f, 2f, 5.4f));
            RobotWorld world = new RobotWorld(geometry).Player("p1", Player.X, Player.Z);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);

            world.TickUntil(() => world.Of(RobotEventKind.AimStarted).Count == 5, 120f);

            List<Vector3> posts = world.Of(RobotEventKind.Fired).Where(e => e.ShotSeq % 3 == 1).Select(e => e.Muzzle).ToList();
            Assert.True(posts.Count >= 4);
            for (int n = 1; n < posts.Count; n++)
            {
                Assert.True(Vector3.Distance(posts[n - 1], posts[n]) >= 2f - 1e-3f);
            }
        }

        [Fact]
        public void Interrupted_robot_stays_frozen_0_5_s_then_moves_to_its_new_point()
        {
            RobotWorld world = Open();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 6.1f);
            world.TickUntil(soldier, RobotState.Aiming);
            Vector3 post = soldier.Position;

            world.System.ApplyDamage(soldier.Id, 30, "p1");
            world.Tick(15);
            Assert.Equal(post, soldier.Position);

            world.Tick(2);
            Assert.Equal(RobotState.Repositioning, soldier.State);
            Assert.NotEqual(post, soldier.Position);
        }

        [Theory]
        [InlineData(1f)]
        [InlineData(-1f)]
        public void Advancing_without_a_clear_line_for_6_s_flanks_by_the_shortest_side(float shortSide)
        {
            RobotWorld world = PerchedBehindWall(shortSide);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            Vector3 start = soldier.Position;

            // Ni chemin ni ligne dégagée : il reste sur place, en Avance, pendant 6 s.
            world.Tick(179);
            Assert.Equal(RobotState.Advancing, soldier.State);
            Assert.Equal(start, soldier.Position);

            world.Tick();
            Assert.Equal(RobotState.Repositioning, soldier.State);

            world.TickUntil(soldier, RobotState.Aiming);
            Assert.True(soldier.Position.X * shortSide > 2f);
            Assert.Equal(8f, Vector3.Distance(Player, soldier.Position), 2);
            Assert.True(world.LineClear(soldier, "p1"));
        }

        [Fact]
        public void Repositioning_without_a_clear_line_for_6_s_picks_a_flanking_point()
        {
            RobotWorld world = Open();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 8.1f);
            world.TickUntil(soldier, RobotState.Repositioning);
            world.Tick();
            Vector3 first = soldier.Destination;

            // Un mur tombe entre lui et sa cible pendant qu'il rejoint son poste. Le trajet dure
            // moins de 6 s : le test avance la minuterie interne à 5 s sans ligne dégagée.
            world.Geometry.AddBox(new Vector3(-20f, 0f, 2f), new Vector3(3f, 2.5f, 2.4f));
            world.Tick();
            soldier.NoLineSeconds = 5f;
            world.Tick(29);
            Assert.Equal(RobotState.Repositioning, soldier.State);
            Assert.Equal(first, soldier.Destination);

            world.Tick(2);
            Assert.Equal(RobotState.Repositioning, soldier.State);
            Assert.NotEqual(first, soldier.Destination);
            Assert.True(soldier.Destination.X > 3f);
            Assert.True(world.Geometry.IsLineClear(soldier.Destination + new Vector3(0f, 1.3f, 0f), world.Players[0].CameraPosition));
        }

        [Fact]
        public void The_0_5_s_interruption_runs_out_even_with_nobody_to_target()
        {
            RobotWorld world = Open();
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 6.1f);
            world.TickUntil(soldier, RobotState.Aiming);
            Vector3 post = soldier.Position;
            world.System.ApplyDamage(soldier.Id, 30, "p1");

            world.Player("p1", Player.X, Player.Z, standing: false);
            world.Tick(15);
            world.Player("p1", Player.X, Player.Z);
            world.Tick(2);

            Assert.NotEqual(post, soldier.Position);
        }

        [Fact]
        public void Marksman_changes_post_after_2_shots_and_prefers_the_largest_distance_available()
        {
            RobotWorld world = Open();
            Robot marksman = world.Arrived(RobotType.Marksman, 0.1f, 6.1f);

            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == 5, 120f);

            List<Vector3> posts = world.Of(RobotEventKind.Fired).Select(e => e.Muzzle - new Vector3(0f, 1.4f, 0f)).ToList();
            Assert.Equal(posts[0], posts[1]);
            Assert.True(Vector3.Distance(posts[1], posts[2]) >= 2f);
            Assert.Equal(posts[2], posts[3]);
            Assert.True(Vector3.Distance(posts[3], posts[4]) >= 2f);

            // Parti de 6 m, il s'installe sur le plus grand cercle, une case en deçà des 12 m, et y reste.
            Assert.Equal(11.8f, Vector3.Distance(Player, posts[0]), 3);
            Assert.Equal(11.8f, Vector3.Distance(Player, posts[2]), 3);
            Assert.Equal(11.8f, Vector3.Distance(Player, posts[4]), 3);
        }

        [Fact]
        public void Marksman_in_a_small_room_takes_the_largest_circle_that_fits()
        {
            var geometry = new FakeWorldGeometry(-4f, -4f, 4f, 4f);
            RobotWorld world = new RobotWorld(geometry).Player("p1", Player.X, Player.Z);
            Robot marksman = world.Arrived(RobotType.Marksman, 0.1f, 2.1f);

            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == 3, 120f);

            // Cercles essayés : 12 m, 10,5 m, 9 m… Le premier qui tient dans la pièce fait 4,5 m ou moins.
            float distance = Vector3.Distance(Player, world.Of(RobotEventKind.Fired)[2].Muzzle - new Vector3(0f, 1.4f, 0f));
            Assert.InRange(distance, 2.9f, 4.6f);
        }

        [Fact]
        public void Brute_never_enters_InCover_nor_Repositioning_it_advances_aims_fires_and_starts_again()
        {
            RobotWorld world = new RobotWorld(FakeWorldGeometry.Street()).Player("p1", 0f, 0f);
            Robot brute = world.Arrived(RobotType.Brute, -3f, 9f);
            var states = new List<RobotState>();
            world.AfterTick = () =>
            {
                if (states.Count == 0 || states[states.Count - 1] != brute.State)
                {
                    states.Add(brute.State);
                }
            };

            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count == 3, 120f);

            Assert.Equal(
                new[]
                {
                    RobotState.Advancing, RobotState.Aiming, RobotState.Firing,
                    RobotState.Advancing, RobotState.Aiming, RobotState.Firing,
                    RobotState.Advancing, RobotState.Aiming, RobotState.Firing,
                },
                states);
        }

        [Fact]
        public void Brute_whose_aim_line_is_cut_goes_back_to_Advancing()
        {
            RobotWorld world = Open();
            Robot brute = world.Arrived(RobotType.Brute, 0.1f, 4.1f);
            world.TickUntil(brute, RobotState.Aiming);

            world.Geometry.AddBox(new Vector3(-1f, 0f, 2f), new Vector3(1f, 2.5f, 2.4f));
            world.Tick(16);

            Assert.Equal(RobotState.Advancing, brute.State);
            Assert.False(brute.HasAttackToken);
        }
    }
}
