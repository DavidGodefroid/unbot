using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotAnimatorTests
    {
        private const float Tolerance = 1e-4f;

        private static float Arrival => SimRig.Balance.Robots.ArrivalDurationSeconds;

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void The_drop_falls_from_above_lands_and_powers_the_eyes_up(RobotType type)
        {
            var rig = new AnimatorRig(type);
            float rest = rig.Model.Segments[0].Pivot.Y;
            var heights = new List<float>();
            var eyes = new List<float>();
            for (float t = 0f; t <= Arrival * RobotAnimator.FallShare; t += AnimatorRig.Frame)
            {
                rig.Step(RobotState.Arriving, t);
                heights.Add(rig.Root.Position.Y - rest);
                eyes.Add(rig.Animator.EyeGlow);
            }

            Assert.GreaterOrEqual(heights[0], 1.5f - Tolerance, "chute d'au moins 1,5 m");
            Assert.That(heights, Is.Ordered.Descending);
            Assert.That(eyes, Is.Ordered.Ascending);
            Assert.AreEqual(0f, eyes[0], Tolerance);

            rig.Step(RobotState.Arriving, Arrival * (1f + RobotAnimator.FallShare) / 2f);
            Assert.AreEqual(0f, rig.Root.Position.Y - rest, 0.05f * rig.Config.BodyHeightMeters, "posé : le corps et sa gemme ne bougent plus");
            int shin = rig.SegmentOf(SegmentKind.Shin);
            if (shin >= 0)
            {
                Quaternion bend = Quaternion.Normalize(Quaternion.Inverse(rig.Animator.Segments[shin - 1].Rotation) * rig.Animator.Segments[shin].Rotation);
                Assert.Greater(2f * MathF.Acos(Math.Clamp(MathF.Abs(bend.W), 0f, 1f)), 0.05f, "le robot se tasse sur ses genoux à l'atterrissage");
            }

            rig.Step(RobotState.Arriving, Arrival);
            Assert.AreEqual(1f, rig.Animator.EyeGlow, Tolerance);
        }

        [Test]
        public void Each_bullet_of_the_soldier_burst_kicks_the_gun_back()
        {
            var rig = new AnimatorRig(RobotType.Soldier);
            int gun = rig.SegmentOf(SegmentKind.Gun);
            float interval = SimRig.Balance.Robots.BurstIntervalSeconds;
            float kick = RobotAnimator.RecoilRadii * rig.Config.BodyRadiusMeters;
            for (int k = 0; k < rig.Config.ShotsPerBurst; k++)
            {
                rig.Step(RobotState.Firing, k * interval);
                Assert.AreEqual(kick, rig.Animator.Recoil, Tolerance, $"balle {k}");
                Assert.AreEqual(rig.Model.Segments[gun].Pivot.Z + rig.Root.Position.Z - kick, rig.Animator.Segments[gun].Position.Z, Tolerance);
                rig.Step(RobotState.Firing, (k * interval) + (interval * 0.9f));
                Assert.Less(rig.Animator.Recoil, kick / 3f, "le canon revient");
            }

            rig.Step(RobotState.Firing, rig.Config.ShotsPerBurst * interval);
            Assert.Less(rig.Animator.Recoil, kick / 3f, "pas de balle de plus que la rafale");
        }

        [Test]
        public void A_hit_flares_the_weak_point_then_fades()
        {
            var rig = new AnimatorRig(RobotType.Soldier);
            rig.Step(RobotState.Advancing, 0f);
            Assert.AreEqual(1f, rig.Animator.WeakGlow, Tolerance);
            rig.Step(RobotState.Advancing, 0f, health: rig.Config.Health - 10);
            Assert.AreEqual(1f, rig.Animator.HitFlash, Tolerance);
            Assert.AreEqual(2.5f, rig.Animator.WeakGlow, Tolerance);
            for (int i = 0; i < 15; i++)
            {
                rig.Step(RobotState.Advancing, 0f, health: rig.Config.Health - 10);
            }

            Assert.Less(rig.Animator.HitFlash, 0.1f);
        }

        [Test]
        public void Bad_inputs_are_refused_or_tamed()
        {
            Assert.Throws<ArgumentNullException>(() => new RobotAnimator(null, SimRig.Balance.Robots));
            Assert.Throws<ArgumentNullException>(() => new RobotAnimator(RobotModelsTests.Model(RobotType.Scout), null));
            var rig = new AnimatorRig(RobotType.Scout);
            Assert.Throws<ArgumentNullException>(() => rig.Animator.Update(null, 0f, 0f));
            rig.Step(RobotState.Advancing, 0f, dt: float.NaN);
            Assert.IsFalse(float.IsNaN(rig.Root.Position.Y));
        }
    }
}
