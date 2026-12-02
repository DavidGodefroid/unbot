using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>
    /// Annexe B : « Sans ligne dégagée depuis 6 s, il contourne par le côté le plus court. » Cas où
    /// le cercle des postes ne donne aucun point : le robot doit quand même aller là d'où il voit sa cible.
    /// </summary>
    public class RobotLivenessTests
    {
        /// <summary>Limite de l'invariant de vivacité : 2 × <c>flank_after_s</c>.</summary>
        private const float Limit = 12f;

        [Fact]
        public void A_soldier_keeps_coming_back_into_view_for_10_minutes()
        {
            // Partie de 10 minutes, salon, graine 128, hors ligne : le Soldat n° 2 restait de la 47e
            // seconde à la fin en (-2,27 ; 2,30), derrière la bibliothèque, à 4,8 m du joueur. Le cercle
            // de ce rayon sort des murs du salon : ni nouveau poste ni point de contournement. Ici, même
            // position et même joueur : sans la correction il se fige après quelques rafales.
            var world = new RobotWorld(FakeWorldGeometry.LivingRoom()).Player("p1", 0.1f, -1.9f);
            Robot soldier = world.Spawn(RobotType.Soldier, -2.266429f, 2.3021157f);
            var liveness = new LivenessMonitor(world.Geometry, RobotWorld.Config, RobotWorld.Dt);
            world.AfterTick = () => Assert.Null(liveness.Observe(world.System.Robots, world.Players[0].CameraPosition, true));

            world.Tick(RobotWorld.Steps(600f));

            // Rafales de 3 balles, pause de 3 s : bien plus d'une rafale par minute.
            Assert.True(world.Of(RobotEventKind.Fired).Count > 30, $"{world.Of(RobotEventKind.Fired).Count} tirs en 10 minutes");
            Assert.InRange(liveness.WorstSeconds, 0f, Limit);
        }

        [Fact]
        public void A_brute_a_few_centimetres_from_its_line_of_fire_steps_to_the_centre_of_its_cell()
        {
            // Salon, graine 275, 13 500 points d'expérience : la Brute restait 5 minutes en
            // (-1,35 ; 1,89). Du centre de sa case (-1,3 ; 1,9) la ligne passe à 4 cm du coin de la
            // bibliothèque ; de là où elle était, 5 cm à côté, elle est coupée.
            var world = new RobotWorld(FakeWorldGeometry.LivingRoom()).Player("p1", -0.7f, -1.1f);
            Robot brute = world.Spawn(RobotType.Brute, -1.3518319f, 1.8931816f);
            Assert.False(world.LineClear(brute, "p1"));
            Assert.True(world.Geometry.IsLineClear(new Vector3(-1.3f, 1.2f, 1.9f), world.Players[0].CameraPosition));

            // Arrivée de 1,5 s, un pas vers le centre de la case (elle vise dès que la ligne se dégage), visée de 0,8 s.
            Vector3 start = brute.Position;
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count > 0, 4f);

            Assert.InRange(brute.Position.X, start.X + 0.01f, -1.3f + 1e-3f);
            Assert.InRange(brute.Position.Z, start.Z, 1.9f + 1e-3f);
            Assert.True(world.Of(RobotEventKind.Fired)[0].LineClear);
        }

        [Fact]
        public void A_target_visible_from_nowhere_leaves_the_robot_where_it_is()
        {
            // Joueur enfermé entre quatre murs : aucune case ne le voit. Le robot ne tourne pas en rond.
            var geometry = new FakeWorldGeometry(-10f, -10f, 10f, 10f);
            geometry.AddBox(new Vector3(-1f, 0f, -1f), new Vector3(1f, 2.5f, -0.8f));
            geometry.AddBox(new Vector3(-1f, 0f, 0.8f), new Vector3(1f, 2.5f, 1f));
            geometry.AddBox(new Vector3(-1f, 0f, -0.8f), new Vector3(-0.8f, 2.5f, 0.8f));
            geometry.AddBox(new Vector3(0.8f, 0f, -0.8f), new Vector3(1f, 2.5f, 0.8f));
            var world = new RobotWorld(geometry).Player("p1", 0.1f, 0.1f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0.1f, 6.1f);
            var liveness = new LivenessMonitor(geometry, RobotWorld.Config, RobotWorld.Dt);
            world.AfterTick = () => Assert.Null(liveness.Observe(world.System.Robots, world.Players[0].CameraPosition, true));

            world.Tick(RobotWorld.Steps(30f));

            // Le moniteur ne compte pas ce temps : le joueur n'est pas atteignable.
            Assert.Empty(world.Of(RobotEventKind.Fired));
            Assert.Equal(0f, liveness.WorstSeconds);

            // Un mur tombe : en moins de 12 s le robot a bougé ou retrouvé sa ligne, puis il tire.
            geometry.RemoveBox(2);
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count > 0, 20f);
            Assert.InRange(liveness.WorstSeconds, 0f, Limit);
        }
    }
}
