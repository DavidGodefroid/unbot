using System.Collections.Generic;
using System.Linq;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Raccord des tirs du joueur : cibles, arrondi des dégâts, points, résumé de rencontre.</summary>
    public class PlayerShotWiringTests
    {
        private static SimWorld Fight(params RobotType[] robots)
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(robots);
            world.StartFirstGroup();
            return world;
        }

        // Dégâts en réels (baisse avec la distance) contre vie entière : arrondi au plus proche,
        // la demie vers le haut, 1 au moins pour une balle qui touche.
        [Theory]
        [InlineData(20f, 20)]
        [InlineData(7f, 7)]
        [InlineData(10.49f, 10)]
        [InlineData(10.5f, 11)]
        [InlineData(11.62f, 12)]
        [InlineData(0.2f, 1)]
        [InlineData(0f, 0)]
        [InlineData(-3f, 0)]
        public void Bullet_damage_is_rounded_to_the_nearest_integer_and_is_at_least_one(float damage, int expected)
        {
            Assert.Equal(expected, GameSimulation.RoundDamage(damage));
        }

        [Fact]
        public void A_robot_is_invulnerable_for_the_first_half_second_of_its_arrival()
        {
            SimWorld world = Fight(RobotType.Soldier);

            GameEvent shot = world.ShootAt(1, weakPoint: false)!.Value;

            // Annexe B : vulnérable après 0,5 s. Le tir traverse le robot.
            Assert.NotEqual((int)ShotHitKind.Robot, shot.Detail);
            Assert.Equal(0u, shot.Id);
            Assert.Equal(100, world.Robot(1)!.Health);
            Assert.Equal(0, world.Count(GameEventKind.RobotHit));
        }

        [Fact]
        public void A_pistol_bullet_removes_20_from_the_body_and_40_from_the_weak_point()
        {
            SimWorld world = Fight(RobotType.Soldier);
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);

            GameEvent body = world.ShootAt(1, weakPoint: false)!.Value;
            GameEvent first = Assert.Single(world.Of(GameEventKind.RobotHit));
            GameEvent head = world.ShootAt(1, weakPoint: true)!.Value;
            GameEvent second = world.Of(GameEventKind.RobotHit)[1];

            // Section 2 : pistolet 20 dégâts, Soldat 100 de vie ; annexe A : le point faible double.
            Assert.Equal((int)ShotHitKind.Robot, body.Detail);
            Assert.Equal(1u, body.Id);
            Assert.Equal(WeaponId.Pistol, body.Weapon);
            Assert.False(body.Flag);
            Assert.Equal(world.Pose.Position, body.Position);
            Assert.Equal(20, first.Amount);
            Assert.Equal(80, first.Detail);
            Assert.False(first.Flag);
            Assert.True(head.Flag);
            Assert.Equal(40, second.Amount);
            Assert.Equal(40, second.Detail);
            Assert.True(second.Flag);
            Assert.Equal(40, world.Robot(1)!.Health);
            Assert.Equal(10, world.Sim.Magazine);
        }

        [Fact]
        public void A_shot_at_nothing_hits_the_world_or_nothing_and_still_counts()
        {
            SimWorld world = Fight(RobotType.Soldier);
            world.Pose.LookAt(world.Pose.Position + new System.Numerics.Vector3(0f, -1f, 0.01f));

            world.Step(new PlayerInput(triggerHeld: true, triggerPressed: true));

            GameEvent shot = Assert.Single(world.Of(GameEventKind.PlayerShot));
            Assert.Equal((int)ShotHitKind.World, shot.Detail);
            Assert.Equal(1.6f, shot.Value, 1);
            Assert.Equal(11, world.Sim.Magazine);
        }

        [Fact]
        public void Destroying_the_group_scores_points_and_sends_an_honest_summary()
        {
            SimWorld world = Fight(RobotType.Soldier, RobotType.Scout);
            uint groupStart = world.Of(GameEventKind.GroupStarted)[0].Step;
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 2, 5);

            Assert.True(world.Kill(1));
            Assert.True(world.Kill(2));
            world.Step(2);

            // Section 2 : Soldat 25 points ×1,0 puis Éclaireur 10 points ×1,1 = 11.
            List<GameEvent> destroyed = world.Of(GameEventKind.RobotDestroyed);
            Assert.Equal(2, destroyed.Count);
            Assert.Equal((25, (int)RobotType.Soldier), (destroyed[0].Amount, destroyed[0].Detail));
            Assert.Equal((11, (int)RobotType.Scout), (destroyed[1].Amount, destroyed[1].Detail));
            Assert.Equal(36, world.Sim.StreakScore);
            Assert.Equal(2, world.Sim.StreakKills);
            Assert.Equal(1.2f, world.Sim.Multiplier, 3);
            Assert.Equal(36, world.Sim.BestStreakScore);

            // La durée compte les pas joués, celui de l'arrivée du groupe compris.
            GameEvent ended = Assert.Single(world.Of(GameEventKind.GroupEnded));
            Assert.True(ended.Flag);
            Assert.Equal(2, ended.Amount);
            Assert.Equal(destroyed[1].Step, ended.Step);
            Assert.Equal(EncounterPhase.Intermission, world.Sim.EncounterPhase);
            Assert.Equal(1, world.Sim.GroupsDestroyedInStreak);

            EncounterSummary summary = Assert.Single(world.Backend.Summaries);
            Assert.Same(summary, world.Sim.LastSummary);
            Assert.Equal("fake-1", summary.EncounterId);
            Assert.False(summary.Died);
            Assert.Equal((int)((ended.Step - groupStart + 1) * 1000L / 30), summary.DurationMs);
            Assert.Equal(world.Log.Count(e => e.Kind == GameEventKind.PlayerShot), summary.ShotsFired);
            Assert.Equal(world.Of(GameEventKind.PlayerDamaged).Sum(e => e.Amount), summary.DamageTaken);
            Assert.Equal((1u, 2u), (summary.Kills[0].RobotId, summary.Kills[1].RobotId));
            Assert.All(summary.Kills, kill => Assert.Equal(WeaponId.Pistol, kill.Weapon));
            Assert.Equal(destroyed.Select(e => e.Flag), summary.Kills.Select(k => k.WeakPoint));
            Assert.Equal(destroyed.Select(e => (int)((e.Step - groupStart + 1) * 1000L / 30)), summary.Kills.Select(k => k.AtMs));
            Assert.Equal(summary.DurationMs, summary.Kills[1].AtMs);

            // Le serveur recalcule les mêmes points : la prédiction locale est confirmée telle quelle.
            GameEvent reward = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.True(reward.Flag);
            Assert.Equal(36, reward.Amount);
            Assert.Equal(36, world.Sim.TotalXp);
            Assert.Equal(36, world.Sim.ConfirmedXp);
            Assert.Equal(36, world.Sim.LastReward!.StreakScore);
            Assert.Equal(0, world.Backend.Rejections);
        }

        [Fact]
        public void The_next_group_comes_20_to_40_seconds_later_and_is_the_second_of_the_streak()
        {
            SimWorld world = Fight(RobotType.Scout);
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);
            Assert.True(world.Kill(1));
            uint ended = world.Of(GameEventKind.GroupEnded)[0].Step;
            world.Backend.QueueEncounter(new[] { RobotType.Scout });

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));

            GameEvent second = world.Of(GameEventKind.GroupStarted)[1];
            Assert.InRange((second.Step - ended) / 30.0, 20.0, 40.1);
            Assert.Equal(2u, second.Id);
            Assert.Equal(2, world.Sim.Wave);
            Assert.Equal(2, world.Backend.Delivered[1].Wave);

            // Le robot détruit a disparu après 1 s d'explosion ; le nouveau porte le même identifiant.
            Assert.Equal(RobotState.Arriving, Assert.Single(world.Sim.Robots).State);
        }

        [Fact]
        public void Shots_fired_between_two_groups_are_not_in_the_summary()
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout });
            world.Backend.LatencySteps = 10;
            world.Step(90);
            world.Step(new PlayerInput(triggerHeld: true, triggerPressed: true));
            Assert.Equal(1, world.Count(GameEventKind.PlayerShot));
            world.StartFirstGroup();
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);

            Assert.True(world.Kill(1));

            Assert.Equal(world.Count(GameEventKind.PlayerShot) - 1, world.Backend.Summaries[0].ShotsFired);
        }
    }
}
