using System;
using System.Numerics;
using Game.AR.TierD;
using NUnit.Framework;

namespace Game.AR.Tests.TierD
{
    /// <summary>Pause de mouvement du niveau D (ADR 0016, point 10), sur des séries synthétiques à
    /// 100 Hz. Ordres de grandeur supposés, à mesurer sur le Fairphone 6. Sans Unity.</summary>
    public sealed class MotionPauseDetectorTests
    {
        const double Step = 0.01;
        const float G = MotionPauseDetector.StandardGravity;

        static MotionPauseDetector Detector() => new MotionPauseDetector(OrientationPoseTests.Settings());

        /// <summary>Téléphone tenu en portrait, gravité sur Y, plus un bruit de capteur de 0,02 m/s².</summary>
        static Vector3 Held(Random noise, Vector3 motion) =>
            new Vector3(0f, G, 0f) + motion + (new Vector3((float)noise.NextDouble() - 0.5f, (float)noise.NextDouble() - 0.5f, (float)noise.NextDouble() - 0.5f) * 0.07f);

        [Test]
        public void AStillPhoneNeverPausesAndCanResumeAfterWindowPlusStill()
        {
            var detector = Detector();
            var noise = new Random(1);
            for (int i = 0; i <= 300; i++)
            {
                double t = i * Step;
                detector.Add(t, Held(noise, Vector3.Zero));
                Assert.IsFalse(detector.IsMoving, $"t = {t}");
                Assert.AreEqual(t >= 2.0 - 1e-9, detector.CanResume, $"fenêtre de 1 s puis 1 s d'immobilité, t = {t}");
            }

            Assert.Less(detector.StandardDeviation, 0.05f);
        }

        [Test]
        public void HandTremorAndTurningToAimDoNotPause()
        {
            var detector = Detector();
            var noise = new Random(2);
            for (int i = 0; i <= 500; i++)
            {
                double t = i * Step;
                // Tremblement de 9 Hz, 0,3 m/s², et le téléphone qui tourne d'un quart de tour en
                // 1 s puis revient : la gravité change d'axe, pas de norme.
                float tilt = (float)(Math.PI / 4.0 * (1.0 - Math.Cos(Math.PI * t)));
                var gravity = new Vector3(0f, G * MathF.Cos(tilt), G * MathF.Sin(tilt));
                var tremor = new Vector3(0.3f * (float)Math.Sin(2.0 * Math.PI * 9.0 * t), 0f, 0f);
                detector.Add(t, gravity + tremor + (Held(noise, Vector3.Zero) - new Vector3(0f, G, 0f)));
                Assert.IsFalse(detector.IsMoving, $"t = {t}, écart-type {detector.StandardDeviation}");
            }
        }

        [Test]
        public void WalkingPausesAndResumeWaitsForStillness()
        {
            var detector = Detector();
            var noise = new Random(3);
            double pausedAt = double.NaN;
            for (int i = 0; i <= 400; i++)
            {
                double t = i * Step;
                // Marche à deux pas par seconde : rebond vertical de 3 m/s², balancement de 1 m/s².
                var walk = new Vector3(1f * (float)Math.Sin(2.0 * Math.PI * t), 3f * (float)Math.Sin(2.0 * Math.PI * 2.0 * t), 0f);
                detector.Add(t, Held(noise, walk));
                if (detector.IsMoving && double.IsNaN(pausedAt))
                {
                    pausedAt = t;
                }
            }

            Assert.AreEqual(1.0, pausedAt, 1e-9, "dès la première fenêtre complète");
            Assert.IsTrue(detector.IsMoving);
            Assert.IsFalse(detector.CanResume);

            double resumable = double.NaN;
            for (int i = 401; i <= 800; i++)
            {
                double t = i * Step;
                detector.Add(t, Held(noise, Vector3.Zero));
                if (detector.CanResume && double.IsNaN(resumable))
                {
                    resumable = t;
                }
            }

            Assert.That(resumable, Is.InRange(5.0, 6.05), "la marche sort de la fenêtre en 1 s, puis 1 s d'immobilité");
        }

        [Test]
        public void AGapLongerThanTheWindowStartsOver()
        {
            var detector = Detector();
            var noise = new Random(4);
            for (int i = 0; i <= 250; i++)
            {
                detector.Add(i * Step, Held(noise, Vector3.Zero));
            }

            Assert.IsTrue(detector.CanResume);
            detector.Add(4.0, Held(noise, Vector3.Zero));
            Assert.IsFalse(detector.CanResume, "capteur muet 1,5 s : rien ne prouve l'immobilité");
            detector.Add(4.0, new Vector3(50f, 0f, 0f));
            detector.Add(3.9, new Vector3(50f, 0f, 0f));
            detector.Add(4.01, new Vector3(float.NaN, 0f, 0f));
            Assert.IsFalse(detector.IsMoving, "échantillons répétés, en arrière ou non numériques ignorés");
        }
    }
}
