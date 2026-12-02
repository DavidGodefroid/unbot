using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Règles de la section 2 qui n'avaient pas de test au niveau de la boucle : tir du joueur
    /// arrêté par un obstacle, Brute hors de portée, groupe suivant « un peu plus fort ».</summary>
    public class LoopRuleTests
    {
        private static SimWorld Fight(params RobotType[] robots)
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(robots);
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Sim.Robots.All(robot => robot.State != RobotState.Arriving), 5));
            return world;
        }

        // Section 2, « Visée et tir » : « Un mur réel entre le joueur et le robot bloque le tir. »
        [Fact]
        public void A_bookshelf_between_the_player_and_a_robot_stops_the_shot()
        {
            SimWorld world = Fight(RobotType.Brute);
            Robot brute = world.Robot(1)!;

            // Une bibliothèque de 2 m de haut tombe à 1 m devant le joueur, en travers de la ligne de tir.
            Vector3 eye = world.Pose.Position;
            Vector3 toRobot = Vector3.Normalize(new Vector3(brute.Position.X - eye.X, 0f, brute.Position.Z - eye.Z));
            Vector3 middle = new Vector3(eye.X, 0f, eye.Z) + toRobot;
            world.Geometry.AddBox(middle - new Vector3(0.6f, 0f, 0.6f), middle + new Vector3(0.6f, 2f, 0.6f));
            int health = brute.Health;

            GameEvent shot = world.ShootAt(1, weakPoint: true)!.Value;

            Assert.Equal((int)ShotHitKind.World, shot.Detail);
            Assert.Equal(0u, shot.Id);
            Assert.InRange(shot.Value, 0.1f, 1.7f);
            Assert.Equal(health, brute.Health);
            Assert.Equal(0, world.Count(GameEventKind.RobotHit));

            // Sans la bibliothèque, le même tir touche.
            world.Geometry.RemoveBox(1);
            Assert.Equal((int)ShotHitKind.Robot, world.ShootAt(1, weakPoint: true)!.Value.Detail);
            Assert.True(brute.Health < health);
        }

        // Section 2, tableau « Robots » : Brute, fusil à pompe, portée 6 m.
        [Fact]
        public void A_brute_whose_target_steps_back_beyond_6_metres_fires_out_of_range_and_does_no_damage()
        {
            Assert.Equal(6f, SimWorld.Config.Robots[RobotType.Brute].WeaponRangeMeters);
            SimWorld world = Fight(RobotType.Brute);
            Robot brute = world.Robot(1)!;
            Assert.True(world.StepUntil(() => brute.State == RobotState.Aiming, 30));
            float aimedFrom = Vector2.Distance(new Vector2(brute.Position.X, brute.Position.Z), new Vector2(world.Pose.Position.X, world.Pose.Position.Z));
            Assert.InRange(aimedFrom, 0f, 5.01f);

            // Pendant les 0,8 s de visée, le joueur recule dans le coin opposé : à plus de 6 m du canon.
            Vector3 away = Vector3.Normalize(new Vector3(world.Pose.Position.X - brute.Position.X, 0f, world.Pose.Position.Z - brute.Position.Z));
            Vector3 corner = new Vector3(MathF.Sign(away.X) * 4.3f, 0f, MathF.Sign(away.Z) * 4.3f);
            world.Teleport(corner.X, corner.Z);
            Assert.True(Vector3.Distance(brute.Muzzle, world.Pose.Position) > 6f);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.RobotShot) == 1, 2));

            GameEvent fired = world.Of(GameEventKind.RobotShot)[0];
            Assert.Equal((int)RobotShotOutcome.OutOfRange, fired.Detail);
            Assert.False(fired.Flag);
            Assert.Equal(30, fired.Amount);
            Assert.Equal(0, world.Count(GameEventKind.PlayerDamaged));
            Assert.Equal(100, world.Sim.Health);
        }

        /// <summary>Coût du groupe (annexe A : Éclaireur 1, Soldat 2, Brute 4, Tireur d'élite 4) à l'arrivée
        /// de chacun des quatre premiers groupes d'une partie jouée dans la rue par le joueur simulé.</summary>
        private static List<int> GroupCosts(FakeBackendMode mode, ulong seed, out SimWorld world)
        {
            var game = new SimWorld(FakeWorldGeometry.Street(), seed, mode, start: new Vector3(0.1f, 1.6f, -8.1f));
            var costs = new List<int>();
            game.AfterStep = () =>
            {
                if (game.Sim.Events.Any(e => e.Kind == GameEventKind.GroupStarted))
                {
                    Assert.Equal(0, game.Sim.UnplacedRobots);
                    Assert.Equal(costs.Count + 1, game.Sim.Wave);
                    Assert.Equal(costs.Count, game.Sim.GroupsDestroyedInStreak);
                    costs.Add(game.Sim.Robots.Sum(robot => robot.Config.SpawnCost));
                }
            };
            Assert.True(game.PlayUntil(() => costs.Count == 4, 600));
            Assert.Equal(0, game.Count(GameEventKind.PlayerDied));
            world = game;
            return costs;
        }

        // Section 2 : « Une fois le groupe détruit, un nouveau arrive après 20 à 40 s, un peu plus fort. »
        // Annexe A : budget = base × (1 + 0,15 × (menace − 1)) × (1 + 0,05 × niveau) × (1 + 0,10 × groupes détruits).
        [Fact]
        public void Offline_each_group_destroyed_makes_the_next_one_a_little_stronger()
        {
            List<int> costs = GroupCosts(FakeBackendMode.Offline, seed: 1, out SimWorld world);

            // Rue de 168 m² : base 10. Menace 2 hors connexion, niveau 1 (rien n'est crédité) :
            // 10 × 1,15 × 1,05 = 12,075, puis × 1,1, × 1,2, × 1,3, arrondi à l'entier inférieur.
            Assert.Equal(2, world.Sim.ThreatLevel);
            Assert.Equal(1, world.Sim.Level);
            Assert.Equal("12, 13, 14, 15", string.Join(", ", costs));
            Assert.Equal(0, world.Backend.EncounterRequests);
        }

        [Fact]
        public void Online_each_group_destroyed_makes_the_next_one_a_little_stronger_without_any_scripted_encounter()
        {
            List<int> costs = GroupCosts(FakeBackendMode.Online, seed: 1, out SimWorld world);

            // Mêmes deux premiers groupes ; ensuite le niveau gagné en jouant s'ajoute aux groupes détruits.
            Assert.Equal(2, world.Sim.ThreatLevel);
            Assert.Equal("12, 13", string.Join(", ", costs.Take(2)));
            Assert.True(costs[2] >= 14 && costs[3] >= 15, string.Join(", ", costs));
            Assert.True(costs[3] > costs[2], string.Join(", ", costs));
            Assert.Equal(4, world.Backend.EncounterRequests);
            Assert.Equal(3, world.Backend.GroupsDestroyedInStreak);
            Assert.Equal(0, world.Count(GameEventKind.PlayingOffline));
        }
    }
}
