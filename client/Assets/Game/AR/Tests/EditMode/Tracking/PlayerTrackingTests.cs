using System;
using System.Numerics;
using Game.AR.Tracking;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Vitesse estimée et lissée de la caméra, et seuil de luminosité.</summary>
    public sealed class PlayerTrackingTests
    {
        const double Frame = 1.0 / 60.0;

        /// <summary>Marche à vitesse constante pendant <paramref name="frames"/> images, avec un
        /// tremblement de la main de ± <paramref name="jitter"/> mètres d'une image à l'autre.</summary>
        static Vector3 Walk(VelocityEstimator estimator, Vector3 velocity, int frames, float jitter = 0f, double start = 0.0)
        {
            Vector3 position = Vector3.Zero;
            for (int n = 0; n <= frames; n++)
            {
                position = velocity * (float)(n * Frame);
                var shake = new Vector3(0f, n % 2 == 0 ? jitter : -jitter, 0f);
                estimator.Add(position + shake, start + (n * Frame));
            }

            return position;
        }

        [Test]
        public void SteadyWalkIsMeasuredExactly()
        {
            var estimator = new VelocityEstimator();
            Assert.AreEqual(Vector3.Zero, estimator.Velocity);
            estimator.Add(Vector3.Zero, 10.0);
            Assert.AreEqual(Vector3.Zero, estimator.Velocity, "une seule pose");

            var walking = new Vector3(1.2f, 0f, -0.5f);
            Walk(estimator = new VelocityEstimator(), walking, 2);
            Assert.AreEqual(0f, Vector3.Distance(walking, estimator.Velocity), 1e-3f, "dès la deuxième pose");
            Walk(estimator, walking, 120);
            Assert.AreEqual(0f, Vector3.Distance(walking, estimator.Velocity), 1e-3f);
        }

        [Test]
        public void HandShakeIsSmoothedOut()
        {
            // 5 mm d'une image à l'autre : 0,6 m/s en vitesse instantanée, presque rien sur la fenêtre.
            var estimator = new VelocityEstimator();
            Walk(estimator, Vector3.Zero, 120, 0.005f);
            Assert.Less(estimator.Velocity.Length(), 0.05f);

            // Course à 15 km/h en tremblant : la vitesse mesurée reste à 2 % près.
            var running = new Vector3(0f, 0f, 15f / 3.6f);
            Walk(estimator = new VelocityEstimator(), running, 180, 0.005f);
            Assert.AreEqual(running.Z, estimator.Velocity.Z, 0.02f * running.Z);
            Assert.AreEqual(running.Length(), estimator.Velocity.Length(), 0.02f * running.Length());
        }

        [Test]
        public void ChangeOfSpeedIsFollowedWithinTheWindow()
        {
            var estimator = new VelocityEstimator();
            Vector3 end = Walk(estimator, new Vector3(2f, 0f, 0f), 60);

            // Arrêt net : après la moitié de la fenêtre il reste de l'élan, après la fenêtre plus rien.
            for (int n = 1; n <= 7; n++)
            {
                estimator.Add(end, 1.0 + (n * Frame));
            }

            Assert.That(estimator.Velocity.X, Is.InRange(0.5f, 1.5f));
            for (int n = 8; n <= 17; n++)
            {
                estimator.Add(end, 1.0 + (n * Frame));
            }

            Assert.AreEqual(0f, estimator.Velocity.Length(), 1e-4f);

            // Fenêtre plus longue : le même arrêt se voit plus tard.
            var slow = new VelocityEstimator(new PoseSettings { VelocityWindow = 1f });
            end = Walk(slow, new Vector3(2f, 0f, 0f), 60);
            for (int n = 1; n <= 17; n++)
            {
                slow.Add(end, 1.0 + (n * Frame));
            }

            Assert.Greater(slow.Velocity.X, 1f);
        }

        [Test]
        public void GapsJumpsAndBadSamplesRestartTheEstimate()
        {
            var walking = new Vector3(1f, 0f, 0f);
            var estimator = new VelocityEstimator();
            Vector3 end = Walk(estimator, walking, 60);

            // Mesures inutilisables : ignorées, l'estimation ne bouge pas.
            estimator.Add(new Vector3(float.NaN, 0f, 0f), 1.0 + Frame);
            estimator.Add(end, double.NaN);
            estimator.Add(new Vector3(float.PositiveInfinity, 0f, 0f), 1.0 + Frame);
            Assert.AreEqual(1f, estimator.Velocity.X, 1e-3f);

            // Même image vue deux fois : pas de division par zéro.
            estimator.Add(end, 1.0);
            Assert.AreEqual(1f, estimator.Velocity.X, 1e-3f);

            // Relocalisation : 3 m en une image (180 m/s) n'est pas une vitesse. La vitesse
            // d'avant le saut est gardée, ni pic ni remise à zéro (voir VelocitySafetyTests).
            estimator.Add(end + new Vector3(3f, 0f, 0f), 1.0 + Frame);
            Assert.AreEqual(1f, estimator.Velocity.X, 1e-3f, "saut en attente : vitesse inchangée");
            estimator.Add(end + new Vector3(3f, 0f, 0f) + (walking * (float)Frame), 1.0 + (2 * Frame));
            Assert.AreEqual(1f, estimator.Velocity.X, 1e-2f, "repart de la pose d'après le saut");
            Assert.AreEqual(1f, estimator.Velocity.Length(), 1e-2f);

            // Appli en pause 2 s, puis horloge qui recule : remise à zéro.
            estimator.Add(end + new Vector3(4f, 0f, 0f), 3.5);
            Assert.AreEqual(Vector3.Zero, estimator.Velocity);
            Walk(estimator = new VelocityEstimator(), walking, 30);
            estimator.Add(Vector3.Zero, 0.1);
            Assert.AreEqual(Vector3.Zero, estimator.Velocity);

            Walk(estimator, walking, 30, 0f, 5.0);
            Assert.AreNotEqual(Vector3.Zero, estimator.Velocity);
            estimator.Reset();
            Assert.AreEqual(Vector3.Zero, estimator.Velocity);
        }

        [Test]
        public void VeryHighFrameRateOverflowsNothing()
        {
            // 1 000 images par seconde : plus de poses par fenêtre que de places en mémoire.
            var estimator = new VelocityEstimator();
            for (int n = 0; n <= 2000; n++)
            {
                estimator.Add(new Vector3(0f, 0f, 3f * n / 1000f), n / 1000.0);
            }

            Assert.AreEqual(3f, estimator.Velocity.Z, 1e-2f);
        }

        [Test]
        public void LightIsInsufficientBelowTheLowThresholdUntilAboveTheHighOne()
        {
            var gate = new LightGate();
            Assert.IsTrue(gate.IsSufficient, "avant toute estimation");
            gate.Update(0.5f);
            Assert.IsTrue(gate.IsSufficient);
            gate.Update(0.15f);
            Assert.IsTrue(gate.IsSufficient, "entre les deux seuils : pas de changement");
            gate.Update(0.11f);
            Assert.IsFalse(gate.IsSufficient);
            gate.Update(0.15f);
            Assert.IsFalse(gate.IsSufficient, "entre les deux seuils : toujours insuffisant");
            gate.Update(0.19f);
            Assert.IsTrue(gate.IsSufficient);

            // Sans estimation (appareil ou plateforme qui n'en donne pas) : jamais de pause.
            gate.Update(0f);
            Assert.IsFalse(gate.IsSufficient);
            gate.Update(null);
            Assert.IsTrue(gate.IsSufficient);
            gate.Update(0f);
            gate.Update(float.NaN);
            Assert.IsTrue(gate.IsSufficient);

            var strict = new LightGate(new PoseSettings { MinBrightness = 0.4f, ResumeBrightness = 0.4f });
            strict.Update(0.39f);
            Assert.IsFalse(strict.IsSufficient);
            strict.Update(0.41f);
            Assert.IsTrue(strict.IsSufficient);
        }

        [Test]
        public void SettingsOutOfDomainAreRejected()
        {
            Assert.AreEqual(0.25f, new PoseSettings().ValidatedCopy().VelocityWindow);
            Assert.Throws<ArgumentException>(() => new PoseSettings { VelocityWindow = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new PoseSettings { MaxSampleGap = float.NaN }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new PoseSettings { MaxPlausibleSpeed = -1f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new PoseSettings { MinBrightness = 0.3f, ResumeBrightness = 0.2f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new VelocityEstimator(new PoseSettings { VelocityWindow = -1f }));
            Assert.Throws<ArgumentException>(() => new LightGate(new PoseSettings { MinBrightness = -0.1f }));
        }
    }
}
