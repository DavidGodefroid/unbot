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

        /// <summary>Tibia porté par une cuisse.</summary>
        private static int Shin(AnimatorRig rig, int leg) => Enumerable.Range(0, rig.Model.Segments.Count).Single(i => rig.Model.Segments[i].Parent == leg && rig.Model.Segments[i].Kind == SegmentKind.Shin);

        /// <summary>Point le plus bas d'une patte (bas de son patin) dans la pose courante, repère de la base du corps.</summary>
        private static Vector3 Foot(AnimatorRig rig, int leg)
        {
            int shin = Shin(rig, leg);
            ModelPart foot = rig.Model.Parts.Where(p => p.Segment == shin).OrderBy(p => p.Min.Y).First();
            return rig.Posed(shin, new Vector3(foot.Center.X, foot.Min.Y, foot.Center.Z));
        }

        /// <summary>Angle au genou (radians) entre la cuisse et le tibia, dans la pose courante.</summary>
        private static float KneeAngle(AnimatorRig rig, int leg)
        {
            Vector3 hip = rig.Animator.Segments[leg].Position, knee = rig.Animator.Segments[Shin(rig, leg)].Position;
            Vector3 thigh = Vector3.Normalize(hip - knee), shin = Vector3.Normalize(Foot(rig, leg) - knee);
            return MathF.Acos(Math.Clamp(Vector3.Dot(thigh, shin), -1f, 1f));
        }

        private const float Degree = MathF.PI / 180f;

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

        /// <summary>Reste immobile dans l'état donné pendant <paramref name="seconds"/>.</summary>
        private static void Hold(AnimatorRig rig, RobotState state, float seconds, Vector3 at, Action each = null)
        {
            for (float t = 0f; t < seconds; t += AnimatorRig.Frame)
            {
                rig.Step(state, t, at);
                each?.Invoke();
            }
        }

        [TestCase(RobotType.Soldier)]
        [TestCase(RobotType.Marksman)]
        public void At_rest_in_cover_only_the_legs_fold_feet_on_the_ground_and_eyes_dimmed(RobotType type)
        {
            var rig = new AnimatorRig(type);
            Vector3 rest = rig.Model.Segments[0].Pivot;
            Hold(rig, RobotState.InCover, 1f, rig.Home);
            Assert.AreEqual(0f, Vector3.Distance(rest, rig.Root.Position), Tolerance, "le corps, la cage et la gemme ne bougent pas");
            Assert.AreEqual(Quaternion.Identity, rig.Root.Rotation);
            Assert.AreEqual(0.5f, rig.Animator.EyeGlow, Tolerance);
            var standing = new AnimatorRig(type);
            standing.Step(RobotState.Advancing, 0f);
            foreach (int leg in Legs(rig))
            {
                Assert.AreEqual(0f, Foot(rig, leg).Y, 0.02f, "pied au sol");
                Assert.AreEqual(0f, Vector3.Distance(standing.Animator.Segments[leg].Position, rig.Animator.Segments[leg].Position), Tolerance, "la hanche ne bouge pas");
                Assert.Less(KneeAngle(rig, leg), KneeAngle(standing, leg) - (8f * Degree), "la patte se plie au genou");
            }
        }

        [TestCase(RobotType.Soldier)]
        [TestCase(RobotType.Marksman)]
        public void Walking_to_cover_does_not_crouch_and_folded_legs_make_no_step(RobotType type)
        {
            var rig = new AnimatorRig(type);
            int steps = 0;
            Vector3 at = rig.Home;
            rig.Step(RobotState.InCover, 0f, at);
            for (float t = AnimatorRig.Frame; t < 2f; t += AnimatorRig.Frame)
            {
                rig.Step(RobotState.InCover, t, at += new Vector3(0f, 0f, rig.Config.SpeedMetersPerSecond * AnimatorRig.Frame));
                steps += rig.Animator.StepsLanded;
                Assert.AreEqual(1f, rig.Animator.EyeGlow, 0.05f, "en marche, debout");
            }

            Assert.Greater(steps, 0, "il marche vers l'abri");
            Hold(rig, RobotState.InCover, 1f, at);
            Hold(rig, RobotState.InCover, 2f, at, () => Assert.AreEqual(0, rig.Animator.StepsLanded, "pattes repliées : aucun pas"));
            Assert.AreEqual(0.5f, rig.Animator.EyeGlow, Tolerance, "replié une fois arrêté");
        }

        [TestCase(RobotType.Soldier)]
        [TestCase(RobotType.Marksman)]
        public void Leaving_cover_unfolds_the_legs_over_the_crouch_time_without_a_jump(RobotType type)
        {
            var rig = new AnimatorRig(type);
            Hold(rig, RobotState.InCover, 1f, rig.Home);
            int leg = Legs(rig).First();
            var standing = new AnimatorRig(type);
            standing.Step(RobotState.Advancing, 0f);
            float rest = KneeAngle(standing, leg), knee = KneeAngle(rig, leg);
            float travel = rest - knee, largest = 0f, elapsed = 0f;
            Assert.Greater(travel, 8f * Degree, "replié avant de sortir");
            while (rest - KneeAngle(rig, leg) > 1e-3f && elapsed < 2f)
            {
                rig.Step(RobotState.Advancing, elapsed, rig.Home);
                largest = MathF.Max(largest, MathF.Abs(KneeAngle(rig, leg) - knee));
                knee = KneeAngle(rig, leg);
                elapsed += AnimatorRig.Frame;
            }

            Assert.AreEqual(RobotAnimator.CrouchSeconds, elapsed, 2f * AnimatorRig.Frame, "dépli sur la durée du repli");
            Assert.Less(largest, 0.25f * travel, "aucun saut d'une image à l'autre");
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

        [TestCase(30f)]
        [TestCase(60f)]
        public void Rotors_never_turn_so_fast_per_frame_that_they_seem_to_stop_or_spin_backwards(float fps)
        {
            var rig = new AnimatorRig(RobotType.Scout);
            int rotor = rig.SegmentOf(SegmentKind.Rotor);
            float symmetry = 2f * MathF.PI / RobotAnimator.RotorSides;
            Quaternion before = rig.Animator.Segments[rotor].Rotation;
            for (int i = 0; i < 30; i++)
            {
                rig.Step(RobotState.Advancing, i / fps, dt: 1f / fps);
                Quaternion now = rig.Animator.Segments[rotor].Rotation;
                float step = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(before, now)), 0f, 1f));
                Assert.That(step, Is.InRange(0.01f, 0.5f * symmetry), $"image {i}");
                before = now;
            }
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
