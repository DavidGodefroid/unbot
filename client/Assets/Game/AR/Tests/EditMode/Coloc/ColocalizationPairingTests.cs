using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Appariement des échantillons de l'hôte aux images du nouveau joueur par leur
    /// date (ADR 0011, point 4), scénarios de la relecture de la pile #308 à #319.</summary>
    public sealed class ColocalizationPairingTests
    {
        [TestCase(5f, 0.05)]
        [TestCase(5f, 0.2)]
        [TestCase(10f, 0.05)]
        [TestCase(10f, 0.2)]
        public void TurningHostIsPairedByDateNotByArrival(float degreesPerSecond, double latency)
        {
            // L'hôte tourne lentement et se dit immobile (pire cas : l'accéléromètre ne voit pas
            // la rotation). Ses images ont 13 ms de retard sur celles du nouveau joueur. Apparié à
            // la réception, l'échantillon a « latency » secondes de retard sur l'image.
            var s = new ColocScenario { Latency = latency, HostFrameLag = 0.013, CodeInHAt = ColocScenario.Turning(degreesPerSecond) };
            s.Session.Start(s.Now);
            s.RunSeconds(2.0);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
            float byDate = s.ErrorAtFiveMetres();

            var atArrival = new AlignmentEstimator();
            for (int i = 0; i < 10; i++)
            {
                double t = 1.0 + (0.1 * i);
                atArrival.Add(s.CodeInHAt(t - latency - 0.013), ColocTestKit.TrueJToH.ApplyInverse(s.CodeInHAt(t)));
            }

            atArrival.TryCompute(out YawTransform old);
            float byArrival = ColocTestKit.MaxError(old, ColocTestKit.RingAround(ColocTestKit.CodeInJ().Position, 5f), out _);
            TestContext.WriteLine($"{degreesPerSecond} °/s, {latency * 1000:F0} ms : apparié par date {byDate * 100f:F1} cm, à la réception {byArrival * 100f:F1} cm à 5 m");
            Assert.Less(byDate, 0.02f);
            Assert.Greater(byArrival, 4f * byDate);
        }

        [Test]
        public void StaleSampleFromBeforeAMoveIsNotPaired()
        {
            // L'hôte était 20 cm plus loin il y a 0,8 s ; un échantillon de ce moment arrive en
            // retard pendant la fenêtre. Le nouveau joueur ne voyait pas encore le code à cette date.
            var s = new ColocScenario();
            Pose before = ColocTestKit.CodeInH();
            var stale = new Pose(before.Position + new Vector3(0.2f, 0f, 0f), before.Rotation);
            s.Session.Start(s.Now);
            s.RunSeconds(0.1);
            s.Inject(s.Now, s.SampleAt(s.Now - 0.8, stale));
            s.RunSeconds(1.3);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
            Assert.AreEqual(0, s.Session.RejectedWindows, "apparié à la réception, il fait rejeter la fenêtre");
            Assert.AreEqual(1, s.Session.UnpairedSamples);
            Assert.Less(s.ErrorAtFiveMetres(), 1e-3f);
        }


        [Test]
        public void EachHostSampleIsPairedOnce()
        {
            // Nouveau joueur à 60 images par seconde, hôte à 10 Hz : une paire par échantillon.
            var s = new ColocScenario { Frame = 1.0 / 60.0 };
            s.Session.Start(s.Now);
            s.RunSeconds(0.75);
            Assert.AreEqual(ColocalizationStep.Observing, s.Session.Step);
            Assert.LessOrEqual(s.Session.Observations, 8);
            Assert.GreaterOrEqual(s.Session.Observations, 5);
        }
    }
}
