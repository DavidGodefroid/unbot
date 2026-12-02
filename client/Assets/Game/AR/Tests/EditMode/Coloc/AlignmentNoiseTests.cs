using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>
    /// Précision de la colocalisation sous un bruit de suivi d'image réaliste (spec, section 5 :
    /// moins de 10 cm d'écart à 5 m). Chaque image perturbe la pose du code vue par le joueur :
    /// position dans une boule de 1 cm, rotation d'un angle uniforme jusqu'à 1° autour d'un
    /// axe au hasard, tirages indépendants d'une image à l'autre. L'écart est mesuré sur des
    /// points à 5 m du code (16 directions, trois hauteurs).
    /// </summary>
    public sealed class AlignmentNoiseTests
    {
        const int Trials = 400;
        const float Target = 0.10f;

        internal struct Measure
        {
            public float Mean;
            public float P95;
            public float Max;
            public int Rejected;

            /// <summary>Pire écart parmi les seules fenêtres acceptées, en mètres.</summary>
            public float AcceptedMax;
        }

        internal static Measure Run(int samples, float position, float angle, uint seed, bool gaussian = false)
        {
            var noise = new TestNoise(seed);
            var settings = new ColocalizationSettings { RequiredSamples = samples };
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = ColocTestKit.CodeInJ();
            Vector3[] ring = ColocTestKit.RingAround(inJ.Position, 5f);
            var worst = new float[Trials];
            float sum = 0f;
            var result = new Measure();
            for (int t = 0; t < Trials; t++)
            {
                var estimator = new AlignmentEstimator(settings);
                for (int k = 0; k < samples * 10 && !estimator.IsFull; k++)
                {
                    estimator.Add(inH, gaussian ? noise.PerturbGaussian(inJ, position, angle) : noise.Perturb(inJ, position, angle));
                }

                Assert.IsTrue(estimator.IsFull, "presque toutes les images ignorées pour inclinaison");

                bool accepted = estimator.TryCompute(out YawTransform found);
                worst[t] = ColocTestKit.MaxError(found, ring, out float mean);
                if (accepted)
                {
                    result.AcceptedMax = MathF.Max(result.AcceptedMax, worst[t]);
                }
                else
                {
                    result.Rejected++;
                }

                sum += mean;
            }

            Array.Sort(worst);
            result.Mean = sum / Trials;
            result.P95 = worst[(int)(0.95f * Trials)];
            result.Max = worst[Trials - 1];
            return result;
        }

        [Test]
        public void ErrorAtFiveMetresIsMeasuredForEachWindowLength()
        {
            TestContext.WriteLine("images | écart moyen | 95e centile du pire point | pire | pire des fenêtres acceptées | fenêtres rejetées (sur " + Trials + ")");
            foreach (int n in new[] { 1, 2, 3, 5, 10, 20, 30 })
            {
                Measure m = Run(n, 0.01f, ColocTestKit.Degree, 7u + (uint)n);
                TestContext.WriteLine($"{n,6} | {m.Mean * 100f,8:F1} cm | {m.P95 * 100f,8:F1} cm | {m.Max * 100f,5:F1} cm | {m.AcceptedMax * 100f,5:F1} cm | {m.Rejected}");
            }

            TestContext.WriteLine("Bruit gaussien, écart type 1 cm par axe et 1° par composante de rotation :");
            foreach (int n in new[] { 1, 2, 3, 5, 10, 20, 30 })
            {
                Measure m = Run(n, 0.01f, ColocTestKit.Degree, 7u + (uint)n, gaussian: true);
                TestContext.WriteLine($"{n,6} | {m.Mean * 100f,8:F1} cm | {m.P95 * 100f,8:F1} cm | {m.Max * 100f,5:F1} cm | {m.AcceptedMax * 100f,5:F1} cm | {m.Rejected}");
            }
        }

        [Test]
        public void TenImagesMeetTheTargetAtFiveMetres()
        {
            Measure ten = Run(10, 0.01f, ColocTestKit.Degree, 11u);
            Assert.Less(ten.Max, Target);
            Assert.Less(ten.Mean, 0.04f);
            Assert.AreEqual(0, ten.Rejected, "1 cm et 1° restent sous les seuils de rejet de 3 cm et 2°.");
        }

        [Test]
        public void UnderGaussianNoiseTheWindowIsNeededAndItsRejectionProtects()
        {
            // Bruit gaussien (1 cm et 1° d'écart type par axe) : une image seule dépasse
            // 10 cm ; les fenêtres de 10 images que les seuils de l'annexe E acceptent restent
            // sous la cible, au prix de fenêtres rejetées (à recommencer).
            Measure one = Run(1, 0.01f, ColocTestKit.Degree, 13u, gaussian: true);
            Assert.Greater(one.Max, Target);
            Measure ten = Run(10, 0.01f, ColocTestKit.Degree, 13u, gaussian: true);
            Assert.Less(ten.AcceptedMax, Target);
            Assert.Greater(ten.Rejected, 0);
            Assert.Less(ten.Rejected, Trials / 2);
        }

        [Test]
        public void AveragingReducesTheError()
        {
            Measure three = Run(3, 0.01f, ColocTestKit.Degree, 17u);
            Measure thirty = Run(30, 0.01f, ColocTestKit.Degree, 17u);
            Assert.Less(thirty.Mean, three.Mean * 0.6f);
            Assert.Less(thirty.P95, three.P95);
        }
    }
}
