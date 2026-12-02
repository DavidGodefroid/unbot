using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>« Ne bougez pas » : immobilité de l'hôte d'après l'accéléromètre.</summary>
    public sealed class StillnessDetectorTests
    {
        const double Step = 0.01; // 100 Hz
        static readonly Vector3 Gravity = new Vector3(0f, -1f, 0f);

        /// <summary>Envoie des échantillons de <paramref name="from"/> à <paramref name="to"/>
        /// secondes, gravité plus un tremblement de ±<paramref name="tremor"/> g.</summary>
        static void Feed(StillnessDetector detector, double from, double to, Vector3 gravity, float tremor, uint seed = 1)
        {
            var noise = new TestNoise(seed);
            for (double t = from; t < to - 1e-9; t += Step)
            {
                detector.Add(t, gravity + (new Vector3(noise.Signed(), noise.Signed(), noise.Signed()) * tremor));
            }
        }

        [Test]
        public void PhoneHeldStillBecomesStillAfterTheDuration()
        {
            var detector = new StillnessDetector();
            Feed(detector, 0.0, 0.45, Gravity, 0.01f);
            Assert.IsFalse(detector.IsStill, "moins de 0,5 s");
            Feed(detector, 0.45, 0.6, Gravity, 0.01f, 2);
            Assert.IsTrue(detector.IsStill);
        }

        [Test]
        public void MovementKeepsTheWarningUntilItLeavesTheWindow()
        {
            var detector = new StillnessDetector();
            Feed(detector, 0.0, 1.0, Gravity, 0.01f);
            Assert.IsTrue(detector.IsStill);

            // Un geste de 0,2 g pendant 0,1 s.
            Feed(detector, 1.0, 1.1, Gravity + new Vector3(0.2f, 0f, 0f), 0.01f);
            Assert.IsFalse(detector.IsStill);
            Feed(detector, 1.1, 1.55, Gravity, 0.01f);
            Assert.IsFalse(detector.IsStill, "le geste est encore dans la fenêtre");
            Feed(detector, 1.55, 1.7, Gravity, 0.01f);
            Assert.IsTrue(detector.IsStill);
        }

        [Test]
        public void TiltingThePhoneCountsAsMovement()
        {
            var detector = new StillnessDetector();
            Feed(detector, 0.0, 0.6, Gravity, 0f);
            Assert.IsTrue(detector.IsStill);
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 5f * ColocTestKit.Degree);
            Feed(detector, 0.6, 0.7, Vector3.Transform(Gravity, tilt), 0f);
            Assert.IsFalse(detector.IsStill);
        }

        [Test]
        public void ThresholdIsAShareOfGravityWhateverTheUnit()
        {
            // Mêmes mouvements en g et en m/s² : même verdict.
            var inG = new StillnessDetector();
            var inMs2 = new StillnessDetector();
            Feed(inG, 0.0, 0.6, Gravity, 0.025f, 5);
            Feed(inMs2, 0.0, 0.6, Gravity * 9.81f, 0.025f * 9.81f, 5);
            Assert.IsTrue(inG.IsStill);
            Assert.AreEqual(inG.IsStill, inMs2.IsStill);
            Feed(inG, 0.6, 0.7, Gravity, 0.08f, 6);
            Feed(inMs2, 0.6, 0.7, Gravity * 9.81f, 0.08f * 9.81f, 6);
            Assert.IsFalse(inG.IsStill);
            Assert.AreEqual(inG.IsStill, inMs2.IsStill);
        }

        [Test]
        public void GapOrInvalidSampleRestartsTheWait()
        {
            var detector = new StillnessDetector();
            Feed(detector, 0.0, 0.6, Gravity, 0f);
            Assert.IsTrue(detector.IsStill);
            Feed(detector, 0.9, 1.0, Gravity, 0f);
            Assert.IsFalse(detector.IsStill, "trou de 0,3 s");

            Feed(detector, 1.0, 1.6, Gravity, 0f);
            Assert.IsTrue(detector.IsStill);
            detector.Add(1.6, new Vector3(float.NaN, 0f, 0f));
            Assert.IsFalse(detector.IsStill);
            detector.Add(1.61, Gravity);
            detector.Add(1.61, Gravity);
            Assert.IsFalse(detector.IsStill, "instant qui ne croît pas");
        }

        [Test]
        public void SensorReadingZeroIsNeverStill()
        {
            // Sans accéléromètre, Unity rend un vecteur nul : jamais immobile.
            var detector = new StillnessDetector();
            Feed(detector, 0.0, 1.0, Vector3.Zero, 0f);
            Assert.IsFalse(detector.IsStill);
        }

        [Test]
        public void SettingsOutOfRangeAreRefused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new StillnessDetector(0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new StillnessDetector(0.05f, float.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => new StillnessDetector(float.PositiveInfinity));
            Assert.AreEqual(0.05f, new StillnessDetector().Threshold);
            Assert.AreEqual(0.5f, new StillnessDetector().Duration);
        }
    }
}
