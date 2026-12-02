using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotGaitTests
    {
        private const float Tolerance = 1e-4f;

        private static IEnumerable<int> Legs(AnimatorRig rig) => Enumerable.Range(0, rig.Model.Segments.Count).Where(i => rig.Model.Segments[i].Kind == SegmentKind.Leg);

        /// <summary>Point le plus bas d'une patte dans la pose courante, repère de la base du corps.</summary>
        private static Vector3 Foot(AnimatorRig rig, int segment)
        {
            ModelPart foot = rig.Model.Parts.Where(p => p.Segment == segment).OrderBy(p => p.Min.Y).First();
            Vector3 rest = new Vector3(foot.Center.X, foot.Min.Y, foot.Center.Z) - rig.Model.Segments[segment].Pivot;
            SegmentPose pose = rig.Animator.Segments[segment];
            return pose.Position + Vector3.Transform(rest, pose.Rotation);
        }

        /// <summary>Marche à la vitesse du type, le long de z, pendant <paramref name="seconds"/>.</summary>
        private static int Walk(AnimatorRig rig, float seconds, Action each = null)
        {
            int steps = 0;
            for (float t = 0f; t < seconds; t += AnimatorRig.Frame)
            {
                rig.Step(RobotState.Advancing, t, rig.Home + new Vector3(0f, 0f, t * rig.Config.SpeedMetersPerSecond));
                steps += rig.Animator.StepsLanded;
                each?.Invoke();
            }

            return steps;
        }

        [TestCase(RobotType.Soldier, 4)]
        [TestCase(RobotType.Marksman, 3)]
        [TestCase(RobotType.Brute, 2)]
        public void Each_stride_lands_every_foot_once_or_the_track_twice(RobotType type, int perStride)
        {
            var rig = new AnimatorRig(type);
            int steps = Walk(rig, 6f);
            float strides = rig.Animator.Distance / (RobotAnimator.StrideRadii * rig.Config.BodyRadiusMeters);
            Assert.AreEqual(6f * rig.Config.SpeedMetersPerSecond, rig.Animator.Distance, 0.05f);
            Assert.AreEqual(strides * perStride, steps, perStride + 1, $"{strides} foulées");
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void A_robot_standing_still_makes_no_step_and_keeps_its_legs_at_rest(RobotType type)
        {
            var rig = new AnimatorRig(type);
            int steps = 0;
            for (int i = 0; i < 60; i++)
            {
                rig.Step(RobotState.Advancing, i * AnimatorRig.Frame);
                steps += rig.Animator.StepsLanded;
            }

            Assert.AreEqual(0, steps);
            Assert.AreEqual(0f, rig.Animator.Speed, Tolerance);
            foreach (int leg in Legs(rig))
            {
                Assert.AreEqual(Quaternion.Identity, rig.Animator.Segments[leg].Rotation);
            }
        }

        [TestCase(RobotType.Soldier)]
        [TestCase(RobotType.Marksman)]
        public void Walking_lifts_feet_off_the_ground_and_never_pushes_them_into_it(RobotType type)
        {
            var rig = new AnimatorRig(type);
            float highest = 0f;
            Walk(rig, 3f, () =>
            {
                foreach (int leg in Legs(rig))
                {
                    Vector3 foot = Foot(rig, leg);
                    Assert.GreaterOrEqual(foot.Y, -0.01f, "pied sous le sol");
                    highest = MathF.Max(highest, foot.Y);
                }
            });

            Assert.Greater(highest, 0.05f, "un pied se lève");
        }

        [TestCase(RobotType.Soldier)]
        [TestCase(RobotType.Marksman)]
        public void In_cover_the_body_lowers_with_feet_still_on_the_ground_and_eyes_dimmed(RobotType type)
        {
            var rig = new AnimatorRig(type);
            float rest = rig.Model.Segments[0].Pivot.Y;
            rig.Step(RobotState.InCover, RobotAnimator.CrouchSeconds);
            Assert.Less(rig.Root.Position.Y, rest - (0.1f * rig.Model.HipHeight));
            Assert.AreEqual(0.5f, rig.Animator.EyeGlow, Tolerance);
            foreach (int leg in Legs(rig))
            {
                Assert.AreEqual(0f, Foot(rig, leg).Y, 0.02f, "pied au sol");
            }

            rig.Step(RobotState.InCover, 0f);
            Assert.AreEqual(rest, rig.Root.Position.Y, Tolerance, "la descente part de la pose debout");
        }

        [Test]
        public void The_scout_hovers_tilts_with_its_speed_and_spins_its_rotors()
        {
            var rig = new AnimatorRig(RobotType.Scout);
            int rotor = rig.SegmentOf(SegmentKind.Rotor);
            float rest = rig.Model.Segments[0].Pivot.Y;
            var heights = new List<float>();
            for (int i = 0; i < 60; i++)
            {
                rig.Step(RobotState.Advancing, i * AnimatorRig.Frame);
                heights.Add(rig.Root.Position.Y - rest);
            }

            Assert.Greater(heights.Max() - heights.Min(), 0.01f, "flottement");
            Assert.LessOrEqual(heights.Max(), 0.05f * rig.Config.BodyHeightMeters);
            Assert.AreEqual(Quaternion.Identity, rig.Root.Rotation, "à l'arrêt, à plat");
            Quaternion before = rig.Animator.Segments[rotor].Rotation;
            rig.Step(RobotState.Advancing, 2f);
            Assert.AreNotEqual(before, rig.Animator.Segments[rotor].Rotation, "les rotors tournent");

            int steps = Walk(rig, 2f);
            Assert.AreEqual(0, steps, "un drone ne fait pas de pas");
            float pitch = 2f * MathF.Acos(Math.Clamp(rig.Root.Rotation.W, -1f, 1f));
            Assert.AreEqual(RobotAnimator.MaxTiltRadians, pitch, 0.02f, "pleine vitesse : pleine inclinaison");
            Vector3 nose = Vector3.Transform(Vector3.UnitZ, rig.Root.Rotation);
            Assert.Less(nose.Y, 0f, "le nez plonge vers l'avant");
        }

        [Test]
        public void The_drone_rotors_slow_down_when_it_is_destroyed()
        {
            var rig = new AnimatorRig(RobotType.Scout);
            int rotor = rig.SegmentOf(SegmentKind.Rotor);
            rig.Step(RobotState.Destroyed, 0f);
            Quaternion spin = Quaternion.Normalize(Quaternion.Inverse(rig.Root.Rotation) * rig.Animator.Segments[rotor].Rotation);
            rig.Step(RobotState.Destroyed, 0f);
            Quaternion again = Quaternion.Normalize(Quaternion.Inverse(rig.Root.Rotation) * rig.Animator.Segments[rotor].Rotation);
            Assert.AreEqual(1f, MathF.Abs(Quaternion.Dot(spin, again)), 1e-3f);
        }
    }
}
