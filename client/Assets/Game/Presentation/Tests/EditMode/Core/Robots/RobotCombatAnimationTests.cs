using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotCombatAnimationTests
    {
        private const float Tolerance = 1e-4f;

        private static float Explosion => SimRig.Balance.Robots.DestroyedDurationSeconds;

        [TestCase(RobotState.Arriving, RobotAnimation.Arriving)]
        [TestCase(RobotState.Advancing, RobotAnimation.Moving)]
        [TestCase(RobotState.Repositioning, RobotAnimation.Moving)]
        [TestCase(RobotState.InCover, RobotAnimation.Covering)]
        [TestCase(RobotState.Aiming, RobotAnimation.Aiming)]
        [TestCase(RobotState.Firing, RobotAnimation.Firing)]
        [TestCase(RobotState.Destroyed, RobotAnimation.Destroyed)]
        public void The_animation_follows_the_annex_B_state(RobotState state, RobotAnimation animation)
        {
            Assert.AreEqual(animation, new AnimatorRig(RobotType.Soldier).Step(state, 0.1f).Animation);
        }

        [Test]
        public void The_brute_shot_shakes_the_whole_machine_and_the_gun_follows_its_carrier()
        {
            var rig = new AnimatorRig(RobotType.Brute);
            rig.Step(RobotState.Firing, 0f);
            Assert.Less(rig.Root.Position.Z, -Tolerance);
            int gun = rig.SegmentOf(SegmentKind.Gun);
            float expected = rig.Model.Segments[gun].Pivot.Z + rig.Root.Position.Z - rig.Animator.Recoil;
            Assert.AreEqual(expected, rig.Animator.Segments[gun].Position.Z, Tolerance);
            Assert.AreEqual(float.PositiveInfinity, rig.Animator.ShotAge(-1f));
        }

        [Test]
        public void Aiming_eyes_pulse_faster_as_the_aim_completes()
        {
            int Peaks(float progress)
            {
                var rig = new AnimatorRig(RobotType.Marksman);
                var glow = new List<float>();
                for (int i = 0; i < 120; i++)
                {
                    rig.Step(RobotState.Aiming, i * AnimatorRig.Frame / 4f, aim: progress, dt: AnimatorRig.Frame / 4f);
                    glow.Add(rig.Animator.EyeGlow);
                }

                return Enumerable.Range(1, glow.Count - 2).Count(i => glow[i] > glow[i - 1] && glow[i] >= glow[i + 1]);
            }

            Assert.Greater(Peaks(0.9f), Peaks(0.1f) + 2);
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void Destruction_scatters_the_segments_above_the_ground_then_they_vanish(RobotType type)
        {
            var rig = new AnimatorRig(type);
            Vector3[] rest = rig.Model.Segments.Select(s => s.Pivot).ToArray();
            float ground = -(rig.Home.Y + RobotBody(rig));
            float spread = 0f;
            for (float t = 0f; t <= Explosion; t += AnimatorRig.Frame)
            {
                rig.Step(RobotState.Destroyed, t);
                Assert.AreEqual(0f, rig.Animator.EyeGlow);
                for (int i = 0; i < rest.Length; i++)
                {
                    Assert.GreaterOrEqual(rig.Animator.Segments[i].Position.Y, ground - Tolerance, "jamais sous le sol");
                }

                float now = rest.Select((p, i) => Vector3.Distance(p, rig.Animator.Segments[i].Position)).Sum();
                Assert.GreaterOrEqual(now, spread - Tolerance, "les éclats s'éloignent");
                spread = now;
                Assert.AreEqual(t < 0.75f * Explosion - Tolerance ? 1f : rig.Animator.Scale, rig.Animator.Scale);
            }

            rig.Step(RobotState.Destroyed, Explosion);
            Assert.AreEqual(0f, rig.Animator.Scale, Tolerance);
            Assert.Greater(spread, rig.Config.BodyRadiusMeters);
        }

        private static float RobotBody(AnimatorRig rig) => Game.Core.Robots.RobotBody.BaseOffset(rig.Config);

        [Test]
        public void The_same_robot_explodes_the_same_way_and_another_one_differently()
        {
            Vector3[] Scatter(uint id)
            {
                var rig = new AnimatorRig(RobotType.Soldier, id);
                rig.Step(RobotState.Destroyed, Explosion / 2f);
                return rig.Animator.Segments.Select(s => s.Position).ToArray();
            }

            CollectionAssert.AreEqual(Scatter(3), Scatter(3));
            CollectionAssert.AreNotEqual(Scatter(3), Scatter(4));
            Assert.AreEqual(1f, Debris.Direction(9, 2).Length(), Tolerance);
            Assert.AreEqual(1f, Debris.Axis(9, 2).Length(), Tolerance);
        }
    }
}
