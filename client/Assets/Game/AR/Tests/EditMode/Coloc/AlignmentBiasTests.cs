using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>
    /// Erreurs qui ne se moyennent pas (relecture de la pile #308 à #319) : biais constant du
    /// suivi d'image du nouveau joueur, erreur du décalage caméra vers écran de l'hôte ; et
    /// effet de réutiliser un même échantillon de l'hôte pour plusieurs images.
    /// </summary>
    public sealed class AlignmentBiasTests
    {
        const int Trials = 50;

        static Vector3[] Ring => ColocTestKit.RingAround(ColocTestKit.CodeInJ().Position, 5f);

        /// <summary>Pose du code vue par le nouveau joueur, tournée de <paramref name="yawDegrees"/>
        /// autour de la verticale passant par son centre, puis décalée de <paramref name="shift"/>.</summary>
        static Pose Biased(Pose pose, float yawDegrees, Vector3 shift)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * ColocTestKit.Degree);
            return new Pose(pose.Position + shift, Quaternion.Normalize(turn * pose.Rotation));
        }

        /// <summary>
        /// Pire et moyen écart à 5 m, fenêtres de 10 images sous le bruit borné (1 cm, 1°), avec
        /// un biais constant du nouveau joueur (1 cm dans une direction horizontale, ±1° de
        /// lacet) et une erreur de ±5 mm par axe sur le décalage caméra vers écran de l'hôte
        /// (les 8 coins), dans toutes les combinaisons de signes.
        /// </summary>
        static (float Mean, float Max) Run(float yawBias, float shiftBias, float offsetError, uint seed)
        {
            var noise = new TestNoise(seed);
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = ColocTestKit.CodeInJ();

            // Caméra de l'hôte qui affiche ce code, décalage nul : seule l'erreur compte.
            Quaternion camera = Quaternion.Normalize(inH.Rotation * Quaternion.Conjugate(CodeOnScreen.CameraToImage));
            float sum = 0f, max = 0f;
            int count = 0;
            for (int corner = 0; corner < 8; corner++)
            {
                var error = new Vector3((corner & 1) == 0 ? offsetError : -offsetError, (corner & 2) == 0 ? offsetError : -offsetError, (corner & 4) == 0 ? offsetError : -offsetError);
                var hostSays = new Pose(inH.Position + Vector3.Transform(error, camera), inH.Rotation);
                for (int b = 0; b < 8; b++)
                {
                    float angle = b * MathF.PI / 4f;
                    Pose seen = Biased(inJ, (b & 1) == 0 ? yawBias : -yawBias, shiftBias * new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)));
                    for (int t = 0; t < Trials; t++)
                    {
                        var estimator = new AlignmentEstimator();
                        while (!estimator.IsFull)
                        {
                            estimator.Add(hostSays, noise.Perturb(seen, 0.01f, ColocTestKit.Degree));
                        }

                        estimator.TryCompute(out YawTransform found);
                        max = MathF.Max(max, ColocTestKit.MaxError(found, Ring, out float mean));
                        sum += mean;
                        count++;
                    }
                }
            }

            return (sum / count, max);
        }

        [Test]
        public void ConstantBiasIsNotAveragedAndBreaksTheTarget()
        {
            TestContext.WriteLine("biais (lacet, position, décalage écran) | écart moyen | pire écart, à 5 m, 10 images");
            foreach ((float yaw, float shift, float offset) in new[] { (0f, 0f, 0f), (0f, 0.01f, 0f), (0f, 0f, 0.005f), (1f, 0f, 0f), (1f, 0.01f, 0.005f) })
            {
                (float mean, float max) = Run(yaw, shift, offset, 3u);
                TestContext.WriteLine($"{yaw:F0}°, {shift * 100f:F0} cm, {offset * 1000f:F0} mm | {mean * 100f:F1} cm | {max * 100f:F1} cm");
            }

            // 1° de lacet constant fait 5 m × tan(1°) = 8,7 cm à lui seul : la cible de 10 cm
            // n'est pas tenue au pire point, quel que soit le nombre d'images.
            (float meanAll, float maxAll) = Run(1f, 0.01f, 0.005f, 5u);
            Assert.Greater(maxAll, 0.10f);
            Assert.Greater(meanAll, 0.08f);
            (float meanShift, float maxShift) = Run(0f, 0.01f, 0.005f, 7u);
            Assert.Less(maxShift, 0.10f, "sans biais de lacet, la cible tient");
            Assert.Greater(meanShift, 0.01f, "1 cm de biais reste 1 cm");
        }

        [Test]
        public void ReusingAHostSampleForSeveralImagesKeepsItsNoise()
        {
            // L'hôte publie à 10 Hz, le nouveau joueur voit le code à 30 Hz. Bruit de l'hôte
            // supposé (pose de sa caméra) : 5 mm et 0,5°, tiré une fois par échantillon.
            // Avant l'ADR 0011, 10 images réutilisaient 4 échantillons ; après, 10 paires en ont 10.
            var noise = new TestNoise(19u);
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = ColocTestKit.CodeInJ();
            float reused = 0f, once = 0f, reusedMax = 0f, onceMax = 0f;
            const int trials = 400;
            for (int t = 0; t < trials; t++)
            {
                var a = new AlignmentEstimator(new ColocalizationSettings { MaxPositionSpread = 1f, MaxAngleSpread = 1f, MaxTilt = 1f });
                var b = new AlignmentEstimator(new ColocalizationSettings { MaxPositionSpread = 1f, MaxAngleSpread = 1f, MaxTilt = 1f });
                Pose host = inH;
                for (int i = 0; i < 10; i++)
                {
                    if (i % 3 == 0)
                    {
                        host = noise.Perturb(inH, 0.005f, 0.5f * ColocTestKit.Degree);
                    }

                    a.Add(host, noise.Perturb(inJ, 0.01f, ColocTestKit.Degree));
                    b.Add(noise.Perturb(inH, 0.005f, 0.5f * ColocTestKit.Degree), noise.Perturb(inJ, 0.01f, ColocTestKit.Degree));
                }

                a.TryCompute(out YawTransform fa);
                b.TryCompute(out YawTransform fb);
                float ea = ColocTestKit.MaxError(fa, Ring, out float ma), eb = ColocTestKit.MaxError(fb, Ring, out float mb);
                reused += ma / trials;
                once += mb / trials;
                reusedMax = MathF.Max(reusedMax, ea);
                onceMax = MathF.Max(onceMax, eb);
            }

            TestContext.WriteLine($"échantillon de l'hôte réutilisé : écart moyen {reused * 100f:F2} cm, pire {reusedMax * 100f:F1} cm ; une fois : {once * 100f:F2} cm, pire {onceMax * 100f:F1} cm");
            Assert.Less(once, reused);
        }
    }
}
