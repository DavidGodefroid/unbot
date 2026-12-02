using System;
using System.Numerics;
using Game.AR.Tracking;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// La vitesse estimée vue par la pause de sécurité (spec, section 7 : pause au-dessus de
    /// 15 km/h pendant 3 s). Un déplacement rapide soutenu doit toujours ressortir, à toute
    /// vitesse ; un saut du suivi ne doit pas en fabriquer un. <see cref="Monitor"/> refait le
    /// décompte de <c>SafetyMonitor</c> (<c>Game.Core</c>, interne) : secondes passées sans
    /// interruption strictement au-dessus du seuil.
    /// </summary>
    public sealed class VelocitySafetyTests
    {
        const float PauseKmh = 15f;
        const float PauseSeconds = 3f;
        const float Window = 0.25f;

        /// <summary>Le décompte de <c>SafetyMonitor.Update</c>, sans la reprise.</summary>
        sealed class Monitor
        {
            public float FastSeconds;
            public float LongestFastSeconds;
            public float MaxKmh;
            public bool Paused;

            public void Update(Vector3 velocity, float dt)
            {
                float kmh = velocity.Length() * 3.6f;
                MaxKmh = MathF.Max(MaxKmh, kmh);
                FastSeconds = kmh > PauseKmh ? FastSeconds + dt : 0f;
                LongestFastSeconds = MathF.Max(LongestFastSeconds, FastSeconds);
                Paused |= FastSeconds >= PauseSeconds - 1e-4f;
            }
        }

        static float NextUnit(ref uint seed)
        {
            seed = unchecked((seed * 1664525u) + 1013904223u);
            return ((seed >> 8) / 8388608f) - 1f;
        }

        /// <summary>Trajet rectiligne : départ arrêté (ou lancé si <paramref name="acceleration"/>
        /// est nulle), accélération jusqu'à la vitesse visée, puis croisière. Tremblement de ± 2 mm.</summary>
        static void Drive(float kmh, float hertz, float acceleration, out Monitor monitor, out float cruiseKmh, out float lateFrames)
        {
            var estimator = new VelocityEstimator();
            monitor = new Monitor();
            float target = kmh / 3.6f;
            float dt = 1f / hertz;
            float rampSeconds = acceleration > 0f ? target / acceleration : 0f;
            int frames = (int)((rampSeconds + 6f) * hertz);
            var direction = Vector3.Normalize(new Vector3(0.6f, 0f, 0.8f));
            uint seed = 7u;
            float fastSince = float.NaN;
            lateFrames = 0f;
            for (int n = 0; n <= frames; n++)
            {
                float t = n * dt;
                float speed = t < rampSeconds ? acceleration * t : target;
                float travelled = t < rampSeconds
                    ? 0.5f * acceleration * t * t
                    : (0.5f * acceleration * rampSeconds * rampSeconds) + (target * (t - rampSeconds));
                var shake = new Vector3(NextUnit(ref seed), NextUnit(ref seed), NextUnit(ref seed)) * 0.002f;
                estimator.Add((direction * travelled) + shake, 100.0 + (n * (double)dt));
                monitor.Update(estimator.Velocity, dt);
                if (speed * 3.6f > PauseKmh && float.IsNaN(fastSince))
                {
                    fastSince = t;
                }

                // Une fenêtre de lissage après le passage du seuil, plus deux images (une de
                // retard pour confirmer un pas rapide, une d'arrondi) : la vitesse rendue doit
                // être au-dessus du seuil.
                if (!float.IsNaN(fastSince) && t > fastSince + Window + (2f * dt) && estimator.Velocity.Length() * 3.6f <= PauseKmh)
                {
                    lateFrames++;
                }
            }

            cruiseKmh = estimator.Velocity.Length() * 3.6f;
        }

        [Test]
        public void SustainedTravelIsReportedAtAnySpeed(
            [Values(10f, 20f, 50f, 60f, 90f, 130f, 300f)] float kmh,
            [Values(30f, 60f)] float hertz,
            [Values(0f, 3f)] float acceleration)
        {
            Drive(kmh, hertz, acceleration, out Monitor monitor, out float cruiseKmh, out float lateFrames);
            Console.WriteLine($"{kmh} km/h à {hertz} Hz, accélération {acceleration} m/s² : rendu {cruiseKmh:F1} km/h, plus longue durée au-dessus du seuil {monitor.LongestFastSeconds:F2} s");
            Assert.AreEqual(kmh, cruiseKmh, 0.02f * kmh, "vitesse de croisière rendue telle quelle");
            Assert.AreEqual(0f, lateFrames, "images sous le seuil alors que le trajet le dépasse depuis plus d'une fenêtre");
            if (kmh > PauseKmh)
            {
                Assert.IsTrue(monitor.Paused, "la pause de sécurité se déclenche");
                Assert.GreaterOrEqual(monitor.LongestFastSeconds, 6f - Window - (3f / hertz), "au-dessus du seuil pendant toute la croisière");
            }
            else
            {
                Assert.IsFalse(monitor.Paused);
                Assert.LessOrEqual(monitor.MaxKmh, PauseKmh);
            }
        }

        /// <summary>Marche à 4 km/h pendant 10 s, avec des sauts du suivi aux images données par
        /// <paramref name="jumpAt"/> (rend le saut de l'image n, nul le plus souvent).</summary>
        static Monitor WalkWithJumps(float hertz, Func<int, Vector3> jumpAt, out float endKmh)
        {
            var estimator = new VelocityEstimator();
            var monitor = new Monitor();
            var walking = new Vector3(4f / 3.6f, 0f, 0f);
            float dt = 1f / hertz;
            Vector3 offset = Vector3.Zero;
            uint seed = 11u;
            int frames = (int)(10f * hertz);
            for (int n = 0; n <= frames; n++)
            {
                offset += jumpAt(n);
                var shake = new Vector3(NextUnit(ref seed), NextUnit(ref seed), NextUnit(ref seed)) * 0.002f;
                estimator.Add((walking * (n * dt)) + offset + shake, n * (double)dt);
                monitor.Update(estimator.Velocity, dt);
            }

            endKmh = estimator.Velocity.Length() * 3.6f;
            return monitor;
        }

        [Test]
        public void IsolatedJumpOfFiveMetresMakesNoSpeedPeak([Values(30f, 60f)] float hertz)
        {
            int middle = (int)(5f * hertz);
            Monitor monitor = WalkWithJumps(hertz, n => n == middle ? new Vector3(3f, 0f, 4f) : Vector3.Zero, out float endKmh);
            Console.WriteLine($"saut de 5 m à {hertz} Hz : vitesse maximale rendue {monitor.MaxKmh:F2} km/h");
            Assert.Less(monitor.MaxKmh, 5f, "aucun pic : la marche reste à 4 km/h");
            Assert.AreEqual(0f, monitor.LongestFastSeconds, "SafetyMonitor ne compte aucune seconde rapide");
            Assert.AreEqual(4f, endKmh, 0.2f, "la marche est retrouvée après le saut");
        }

        [Test]
        public void SmallJumpUnderTheThresholdIsABoundedPeak([Values(30f, 60f)] float hertz)
        {
            // 20 cm en une image : 6 ou 12 m/s, sous MaxPlausibleSpeed, donc pris pour un
            // mouvement. Le pic dure au plus une fenêtre de lissage, très loin des 3 s.
            int middle = (int)(5f * hertz);
            Monitor monitor = WalkWithJumps(hertz, n => n == middle ? new Vector3(0f, 0f, 0.2f) : Vector3.Zero, out float endKmh);
            Console.WriteLine($"saut de 20 cm à {hertz} Hz : pic {monitor.MaxKmh:F1} km/h pendant {monitor.LongestFastSeconds:F2} s");
            Assert.LessOrEqual(monitor.LongestFastSeconds, Window + (1f / hertz));
            Assert.IsFalse(monitor.Paused);
            Assert.AreEqual(4f, endKmh, 0.2f);
        }

        [Test]
        public void RepeatedJumpsNeverPauseTheGame([Values(30f, 60f)] float hertz)
        {
            // Relocalisations répétées : un saut de 1 à 5 m toutes les demi-secondes, dans une
            // direction tirée au sort.
            uint seed = 5u;
            int every = (int)(0.5f * hertz);
            Monitor spaced = WalkWithJumps(
                hertz,
                n => n > 0 && n % every == 0
                    ? Vector3.Normalize(new Vector3(NextUnit(ref seed), 0.2f * NextUnit(ref seed), NextUnit(ref seed) + 0.01f)) * (3f + (2f * NextUnit(ref seed)))
                    : Vector3.Zero,
                out float endKmh);
            Console.WriteLine($"sauts toutes les 0,5 s à {hertz} Hz : vitesse maximale rendue {spaced.MaxKmh:F2} km/h");
            Assert.Less(spaced.MaxKmh, 5f);
            Assert.AreEqual(0f, spaced.LongestFastSeconds);
            Assert.AreEqual(4f, endKmh, 0.3f);

            // Suivi qui oscille : un saut à chaque image pendant une seconde, d'un côté puis de
            // l'autre. Aucun pas n'est confirmé par le suivant : la vitesse d'avant est gardée.
            int from = (int)(4f * hertz);
            int to = (int)(5f * hertz);
            Monitor flapping = WalkWithJumps(
                hertz,
                n => n >= from && n < to ? new Vector3(0f, 0f, (n - from) % 2 == 0 ? 2f : -2f) : Vector3.Zero,
                out endKmh);
            Console.WriteLine($"saut à chaque image pendant 1 s à {hertz} Hz : vitesse maximale rendue {flapping.MaxKmh:F2} km/h");
            Assert.Less(flapping.MaxKmh, 5f);
            Assert.AreEqual(4f, endKmh, 0.3f);
        }

        [Test]
        public void TrackingLostInACarThenRecoveredReportsTheSpeedAgain([Values(30f, 60f)] float hertz, [Values(60f, 130f)] float kmh)
        {
            var estimator = new VelocityEstimator();
            var velocity = new Vector3(0f, 0f, kmh / 3.6f);
            float dt = 1f / hertz;
            int n = 0;
            for (; n < (int)(2f * hertz); n++)
            {
                estimator.Add(velocity * (n * dt), n * (double)dt);
            }

            Assert.AreEqual(kmh, estimator.Velocity.Length() * 3.6f, 0.02f * kmh);

            // Suivi perdu une seconde (ArPlayerPose appelle Reset à chaque image), puis repris
            // dans un repère quelconque : la vitesse revient en une fenêtre au plus.
            estimator.Reset();
            Assert.AreEqual(Vector3.Zero, estimator.Velocity, "suivi perdu : SafetyMonitor met en pause sur IsTracking");
            n += (int)hertz;
            var relocated = new Vector3(40f, 0f, -12f);
            int resumed = n;
            int framesToFast = -1;
            for (; n < resumed + (int)hertz; n++)
            {
                estimator.Add(relocated + (velocity * (n * dt)), n * (double)dt);
                if (framesToFast < 0 && estimator.Velocity.Length() * 3.6f > PauseKmh)
                {
                    framesToFast = n - resumed;
                }
            }

            Console.WriteLine($"reprise à {kmh} km/h, {hertz} Hz : au-dessus du seuil après {framesToFast} image(s)");
            Assert.That(framesToFast, Is.InRange(1, 2), "deux images au plus : la deuxième confirme le pas rapide");
            Assert.AreEqual(kmh, estimator.Velocity.Length() * 3.6f, 0.02f * kmh);
        }

        [Test]
        public void SustainedToleranceIsASetting()
        {
            Assert.AreEqual(0.5f, new PoseSettings().ValidatedCopy().SustainedTolerance);
            Assert.Throws<ArgumentException>(() => new PoseSettings { SustainedTolerance = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new PoseSettings { SustainedTolerance = 1f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new PoseSettings { SustainedTolerance = float.NaN }.ValidatedCopy());

            // Marche à 1 m/s puis deux pas à 20 m/s et 31 m/s : écart de 11 m/s, 35 % du plus
            // rapide. Confirmés à 0,5 (déplacement soutenu), saut isolé à 0,3.
            foreach (float tolerance in new[] { 0.5f, 0.3f })
            {
                var estimator = new VelocityEstimator(new PoseSettings { SustainedTolerance = tolerance });
                estimator.Add(Vector3.Zero, 0.0);
                estimator.Add(new Vector3(0.1f, 0f, 0f), 0.1);
                estimator.Add(new Vector3(2.1f, 0f, 0f), 0.2);
                estimator.Add(new Vector3(5.2f, 0f, 0f), 0.3);
                Console.WriteLine($"tolérance {tolerance} : {estimator.Velocity.X:F2} m/s");
                if (tolerance > 0.4f)
                {
                    Assert.Greater(estimator.Velocity.X, 15f);
                }
                else
                {
                    Assert.Less(estimator.Velocity.X, 2f);
                }
            }
        }
    }
}
