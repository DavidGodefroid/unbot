using System;
using System.Numerics;
using Game.AR.Tracking;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Vitesse quand le rendu (60 Hz) va plus vite que la caméra AR (30 Hz, 5 % d'images
    /// perdues au hasard) : poses répétées, datées par l'image caméra comme dans
    /// <c>ArPlayerPose</c> (<see cref="VelocityEstimator.AddFrame"/> ; ADR 0004).</summary>
    public sealed class VelocityFrameTimeTests
    {
        const float PauseKmh = 15f;
        const float PauseSeconds = 3f;
        const double Render = 1.0 / 60.0;
        const long CameraPeriodNs = 33_333_333L;
        const long FirstStampNs = 123_456_789_000L;

        static float NextUnit(ref uint seed)
        {
            seed = unchecked((seed * 1664525u) + 1013904223u);
            return (seed >> 8) / 16777216f;
        }

        /// <summary>Trajet rectiligne lancé à <paramref name="kmh"/> pendant 6 s, image de rendu
        /// par image de rendu : premier passage du seuil, pause (NaN si aucune), rendus sous le
        /// seuil ensuite.</summary>
        static void Drive(float kmh, uint seed, bool datedByCamera, out double firstFast, out double pausedAt, out int slowAfter, out int repeated)
        {
            var estimator = new VelocityEstimator();
            var direction = Vector3.Normalize(new Vector3(0.6f, 0f, 0.8f));
            float speed = kmh / 3.6f;
            float fastSeconds = 0f;
            firstFast = double.NaN;
            pausedAt = double.NaN;
            slowAfter = 0;
            repeated = 0;
            long shownFrame = -1;
            long decidedFrame = -1;
            bool lost = false;
            Vector3 shownPosition = Vector3.Zero;
            for (int n = 0; n < 360; n++)
            {
                double renderTime = 50.0 + (n * Render);

                // Image caméra la plus récente à ce rendu : une nouvelle tous les deux rendus,
                // sauf si elle est perdue (tirage une fois par image caméra).
                long frame = n / 2;
                if (frame != decidedFrame)
                {
                    decidedFrame = frame;
                    lost = shownFrame >= 0 && NextUnit(ref seed) < 0.05f;
                }

                if (frame != shownFrame && !lost)
                {
                    shownFrame = frame;
                    var shake = new Vector3(NextUnit(ref seed), NextUnit(ref seed), NextUnit(ref seed)) * 0.004f;
                    shownPosition = (direction * (speed * frame * (CameraPeriodNs * 1e-9f))) + shake;
                }
                else
                {
                    repeated++;
                }

                if (datedByCamera)
                {
                    estimator.AddFrame(shownPosition, FirstStampNs + (shownFrame * CameraPeriodNs));
                }
                else
                {
                    estimator.Add(shownPosition, renderTime);
                }

                // Décompte de SafetyMonitor (Game.Core, interne), au pas du rendu.
                bool fast = estimator.Velocity.Length() * 3.6f > PauseKmh;
                fastSeconds = fast ? fastSeconds + (float)Render : 0f;
                if (fast && double.IsNaN(firstFast))
                {
                    firstFast = renderTime;
                }

                slowAfter += !fast && !double.IsNaN(firstFast) && double.IsNaN(pausedAt) ? 1 : 0;
                if (double.IsNaN(pausedAt) && fastSeconds >= PauseSeconds - 1e-4f)
                {
                    pausedAt = renderTime;
                }
            }
        }

        [Test]
        public void PauseComesThreeSecondsAfterTheSpeedIsReachedWhenPosesRepeat(
            [Values(15.5f, 50f, 90f, 300f)] float kmh,
            [Values(1u, 2u, 3u, 4u, 5u)] uint seed)
        {
            Drive(kmh, seed, true, out double firstFast, out double pausedAt, out int slowAfter, out int repeated);
            Console.WriteLine($"{kmh} km/h, graine {seed} : seuil passé à {firstFast - 50.0:F3} s, pause à {pausedAt - 50.0:F3} s, {repeated} rendus sur 360 avec une pose répétée");
            Assert.Greater(repeated, 180, "plus d'une pose répétée sur deux rendus");
            Assert.LessOrEqual(firstFast - 50.0, 0.2, "le seuil est passé dès les premières poses");
            Assert.AreEqual(0, slowAfter, "vitesse jamais retombée sous le seuil");
            Assert.AreEqual(PauseSeconds, pausedAt - firstFast, Render + 1e-6, "pause 3 s après, à une image de rendu près");
        }

        // Avant la correction, la pose était datée par le rendu : mesuré sur ce scénario, la
        // vitesse rendue ne passe jamais le seuil de 50 à 300 km/h (chaque pas rapide, suivi
        // d'un pas nul, est pris pour un saut du suivi) et la pause ne vient jamais. Ce test
        // vérifie que le scénario discrimine.
        [Test]
        public void SameTripDatedByTheRenderIsWhatTheFixPrevents([Values(50f, 90f, 300f)] float kmh)
        {
            Drive(kmh, 1u, false, out double firstFast, out double pausedAt, out int slowAfter, out _);
            Console.WriteLine($"{kmh} km/h daté par le rendu : seuil passé à {firstFast - 50.0:F3} s, pause à {pausedAt - 50.0:F3} s, {slowAfter} rendus sous le seuil ensuite");
            Assert.IsTrue(double.IsNaN(pausedAt), "sans la correction, pas de pause");
        }

        [Test]
        public void PoseWithAnUnchangedTimestampIsIgnored()
        {
            var estimator = new VelocityEstimator();
            Assert.IsTrue(estimator.AddFrame(Vector3.Zero, 1_000_000_000L));
            Assert.IsFalse(estimator.AddFrame(new Vector3(5f, 0f, 0f), 1_000_000_000L), "même image caméra : ignorée, même si la position a bougé");
            Assert.IsTrue(estimator.AddFrame(new Vector3(0.1f, 0f, 0f), 1_100_000_000L));
            Assert.AreEqual(1f, estimator.Velocity.X, 1e-4f, "10 cm en 100 ms d'images caméra");
            Assert.IsFalse(estimator.AddFrame(new Vector3(0.1f, 0f, 0f), 1_100_000_000L));
            Assert.AreEqual(1f, estimator.Velocity.X, 1e-4f, "une pose répétée ne fait pas chuter la vitesse");

            // Après une perte du suivi, la même image est de nouveau une première pose.
            estimator.Reset();
            Assert.IsTrue(estimator.AddFrame(new Vector3(0.1f, 0f, 0f), 1_100_000_000L));
            Assert.AreEqual(Vector3.Zero, estimator.Velocity);
        }
    }
}
