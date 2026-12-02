using System;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotEffectsTests
    {
        private const float Tolerance = 1e-4f;

        private static float Explosion => SimRig.Balance.Robots.DestroyedDurationSeconds;

        [Test]
        public void The_effects_of_one_robot_fit_their_triangle_budget()
        {
            Assert.LessOrEqual(RobotEffects.MaxTriangles, RobotBudget.MaxEffectTriangles);
            Assert.AreSame(SimRig.Balance.Robots, new AnimatorRig(RobotType.Scout).Step(RobotState.Arriving, 0f).Robots, "la vue retrouve les réglages communs");
        }

        [Test]
        public void The_laser_shows_only_while_aiming_from_the_muzzle_and_thickens_with_the_aim()
        {
            var rig = new AnimatorRig(RobotType.Marksman);
            rig.Step(RobotState.Advancing, 0f);
            Assert.IsFalse(rig.Effects.Laser.Visible);
            float width = 0f, intensity = 0f, yaw = 1.1f;
            for (float aim = 0f; aim <= 1f; aim += 0.25f)
            {
                rig.Step(RobotState.Aiming, aim, aim: aim, yaw: yaw);
                LaserEffect laser = rig.Effects.Laser;
                Assert.IsTrue(laser.Visible);
                Assert.Greater(laser.Width, width);
                Assert.Greater(laser.Intensity, intensity);
                width = laser.Width;
                intensity = laser.Intensity;
                // Du bout du canon affiché, tourné avec le robot, à la hauteur du canon de Game.Core.
                Vector3 tip = rig.Home + new Vector3(0f, RobotBody.BaseOffset(rig.Config), 0f) + Vector3.Transform(rig.Model.MuzzleTip, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
                Assert.AreEqual(0f, Vector3.Distance(tip, laser.Start), Tolerance, "bout du canon");
                Assert.AreEqual(RobotBody.MuzzleOf(rig.Config, rig.Home).Y, laser.Start.Y, Tolerance);
            }

            Assert.AreEqual(RobotEffects.LaserMaxWidth, width, Tolerance);
            Assert.AreEqual(1f, intensity, Tolerance);
        }

        [TestCase(0f)]
        [TestCase(MathF.PI / 2f)]
        public void Each_bullet_flashes_at_the_tip_of_the_barrel_facing_the_robot_yaw(float yaw)
        {
            var rig = new AnimatorRig(RobotType.Soldier);
            float interval = SimRig.Balance.Robots.BurstIntervalSeconds;
            for (int k = 0; k < rig.Config.ShotsPerBurst; k++)
            {
                rig.Step(RobotState.Firing, k * interval, yaw: yaw);
                GlowEffect flash = rig.Effects.MuzzleFlash;
                Assert.AreEqual(1f, flash.Intensity, Tolerance, $"balle {k}");
                Assert.AreEqual(rig.Config.MuzzleHeightMeters, flash.Position.Y, Tolerance);
                Vector3 forward = new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw));
                Assert.Greater(Vector3.Dot(flash.Position, forward), rig.Config.BodyRadiusMeters, "devant le robot");
                rig.Step(RobotState.Firing, (k * interval) + RobotEffects.FlashSeconds, yaw: yaw);
                Assert.IsFalse(rig.Effects.MuzzleFlash.Visible);
            }

            rig.Step(RobotState.Aiming, 0f);
            Assert.IsFalse(rig.Effects.MuzzleFlash.Visible);
        }

        [Test]
        public void A_heavier_shot_makes_a_bigger_flash()
        {
            float Size(RobotType type)
            {
                var rig = new AnimatorRig(type);
                rig.Step(RobotState.Firing, 0f);
                return rig.Effects.MuzzleFlash.Size;
            }

            Assert.Greater(Size(RobotType.Brute), Size(RobotType.Soldier));
            Assert.Greater(Size(RobotType.Soldier), Size(RobotType.Scout));
        }

        [Test]
        public void A_weak_point_hit_flares_bigger_and_longer_than_a_body_hit()
        {
            var rig = new AnimatorRig(RobotType.Soldier);
            rig.Step(RobotState.Advancing, 0f);
            Assert.IsFalse(rig.Effects.Impact.Visible);

            var at = new Vector3(0.1f, 1.5f, 0.2f);
            rig.View.ObserveHit(7, at, true);
            rig.Step(RobotState.Advancing, 0f);
            Assert.IsTrue(rig.Effects.ImpactOnWeakPoint);
            Assert.AreEqual(1f, rig.Effects.Impact.Intensity, Tolerance);
            Assert.AreEqual(at, rig.Effects.Impact.Position);
            float weakSize = rig.Effects.Impact.Size;
            rig.Step(RobotState.Advancing, 0f, dt: RobotEffects.ImpactSeconds);
            Assert.IsTrue(rig.Effects.Impact.Visible, "l'impact sur le point faible dure plus");

            rig.View.ObserveHit(7, at, false);
            rig.View.ObserveHit(99, at, true);
            rig.Step(RobotState.Advancing, 0f);
            Assert.IsFalse(rig.Effects.ImpactOnWeakPoint);
            Assert.Less(rig.Effects.Impact.Size, weakSize);
            rig.Step(RobotState.Advancing, 0f, dt: RobotEffects.ImpactSeconds);
            Assert.IsFalse(rig.Effects.Impact.Visible);
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void The_explosion_blasts_then_throws_shards_that_stay_above_the_ground(RobotType type)
        {
            var rig = new AnimatorRig(type);
            rig.Step(RobotState.Advancing, 0f);
            Assert.AreEqual(0, rig.Effects.ShardsVisible);
            Assert.IsFalse(rig.Effects.Blast.Visible);

            float spread = -1f;
            for (float t = 0f; t < Explosion; t += AnimatorRig.Frame)
            {
                rig.Step(RobotState.Destroyed, t);
                Assert.AreEqual(t < RobotEffects.BlastShare * Explosion - Tolerance, rig.Effects.Blast.Visible, $"souffle à {t} s");
                Assert.AreEqual(RobotEffects.ShardCount, rig.Effects.ShardsVisible);
                Assert.IsTrue(rig.Effects.Shards.All(s => s.Position.Y >= 0f && s.Size > 0f));
                Assert.IsTrue(rig.Effects.Shards.Any(s => s.Glow) && rig.Effects.Shards.Any(s => !s.Glow), "braises et métal");
                float now = rig.Effects.Shards.Sum(s => new Vector2(s.Position.X, s.Position.Z).Length());
                Assert.GreaterOrEqual(now, spread);
                spread = now;
            }

            rig.Step(RobotState.Destroyed, Explosion);
            Assert.AreEqual(0, rig.Effects.ShardsVisible);
        }

        [Test]
        public void Bad_inputs_are_refused()
        {
            Assert.Throws<ArgumentNullException>(() => new RobotEffects(null, SimRig.Balance.Robots));
            var rig = new AnimatorRig(RobotType.Scout);
            Assert.Throws<ArgumentNullException>(() => new RobotEffects(rig.Model, null));
            Assert.Throws<ArgumentNullException>(() => rig.Effects.Update(null, rig.Animator, 0f, 0f));
            Assert.Throws<ArgumentNullException>(() => rig.Effects.Update(rig.Step(RobotState.Advancing, 0f), null, 0f, 0f));
        }
    }
}
