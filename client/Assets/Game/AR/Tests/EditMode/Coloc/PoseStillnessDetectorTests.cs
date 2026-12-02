using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Immobilité de l'hôte d'après sa pose AR : 5 mm et 0,3° sur 0,5 s (ADR 0011).</summary>
    public sealed class PoseStillnessDetectorTests
    {
        const double Step = 1.0 / 60.0;

        static readonly Pose Start = new Pose(new Vector3(0.2f, 1.3f, -0.4f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f));

        /// <summary>Glisse de la pose de départ jusqu'à <paramref name="shift"/> et
        /// <paramref name="degrees"/> autour d'un axe oblique, en 0,3 s, puis s'arrête.</summary>
        static bool StillAfterDrift(Vector3 shift, float degrees)
        {
            var detector = new PoseStillnessDetector();
            Vector3 axis = Vector3.Normalize(new Vector3(0.3f, 1f, -0.2f));
            for (int i = 0; i <= 18; i++)
            {
                float k = i / 18f;
                var turn = Quaternion.CreateFromAxisAngle(axis, k * degrees * ColocTestKit.Degree);
                detector.Add(i * Step, new Pose(Start.Position + (k * shift), Quaternion.Normalize(turn * Start.Rotation)));
            }

            return detector.IsStill;
        }

        [Test]
        public void StillnessNeedsHalfASecond()
        {
            var detector = new PoseStillnessDetector();
            for (int i = 0; i < 30; i++)
            {
                detector.Add(i * Step, Start);
            }

            Assert.IsFalse(detector.IsStill, "0,48 s");
            detector.Add(30 * Step, Start);
            Assert.IsTrue(detector.IsStill);
        }

        [TestCase(0.004f, 0f, true)]
        [TestCase(0.006f, 0f, false)]
        [TestCase(0f, 0.25f, true)]
        [TestCase(0f, 0.35f, false)]
        public void MovementWithinTheWindowIsMeasuredAgainstTheLatestPose(float metres, float degrees, bool still)
        {
            // La glisse finit à 0,3 s ; à 0,3 s, la fenêtre de 0,5 s ne couvre pas encore 0,5 s.
            Assert.IsFalse(StillAfterDrift(new Vector3(metres, 0f, 0f), degrees));
            var detector = new PoseStillnessDetector();
            Vector3 axis = Vector3.Normalize(new Vector3(0.3f, 1f, -0.2f));
            for (int i = 0; i <= 31; i++)
            {
                float k = Math.Min(1f, i / 18f);
                var turn = Quaternion.CreateFromAxisAngle(axis, k * degrees * ColocTestKit.Degree);
                detector.Add(i * Step, new Pose(Start.Position + new Vector3(k * metres, 0f, 0f), Quaternion.Normalize(turn * Start.Rotation)));
            }

            Assert.AreEqual(still, detector.IsStill);
        }

        [Test]
        public void GapsBackwardTimesAndInvalidPosesResetTheWindow()
        {
            var detector = new PoseStillnessDetector();
            for (int i = 0; i <= 31; i++)
            {
                detector.Add(i * Step, Start);
            }

            Assert.IsTrue(detector.IsStill);
            detector.Add((31 * Step) + 0.25, Start);
            Assert.IsFalse(detector.IsStill, "trou de 0,25 s");

            detector.Reset();
            for (int i = 0; i <= 31; i++)
            {
                detector.Add(i * Step, Start);
            }

            detector.Add(0.1, Start);
            Assert.IsFalse(detector.IsStill, "temps qui recule");
            detector.Add(0.2, new Pose(Start.Position, default));
            Assert.IsFalse(detector.IsStill, "quaternion nul");
            detector.Add(double.NaN, Start);
            Assert.IsFalse(detector.IsStill);
            Assert.Throws<ArgumentOutOfRangeException>(() => new PoseStillnessDetector(0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PoseStillnessDetector(maxAngle: float.NaN));
        }
    }
}
