using System;
using System.Numerics;
using Game.AR.Coloc;
using Game.Core.Contracts;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Machine d'états de la colocalisation du nouveau joueur.</summary>
    public sealed class ColocalizationSessionTests
    {
        [Test]
        public void SoloSessionIsTheIdentity()
        {
            var s = new ColocScenario();
            Assert.AreEqual(ColocalizationStep.Idle, s.Session.Step);
            Assert.AreEqual(ColocalizationState.NotAligned, s.Session.State);
            s.Run(40);
            Assert.AreEqual(ColocalizationStep.Idle, s.Session.Step, "rien sans Start");
            var p = new Vector3(1f, 2f, 3f);
            Assert.AreEqual(p, s.Session.LocalToSquad(p));
        }

        [Test]
        public void TenPairedHostSamplesAlignTheTwoFrames()
        {
            var s = new ColocScenario();
            s.Session.Start(s.Now);
            Assert.AreEqual(ColocalizationState.Aligning, s.Session.State);
            s.RunSeconds(1.0);
            Assert.AreEqual(ColocalizationStep.Observing, s.Session.Step);
            Assert.Less(s.Session.Observations, 10, "une paire par échantillon de l'hôte, pas par image");
            s.RunSeconds(0.3);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
            Assert.AreEqual(ColocalizationState.Aligned, s.Session.State);
            Assert.AreEqual(0, s.Session.UnpairedSamples + s.Session.InvalidSamples);

            foreach (Vector3 p in ColocTestKit.RingAround(ColocTestKit.CodeInJ().Position, 5f))
            {
                Assert.Less(Vector3.Distance(ColocTestKit.TrueJToH.Apply(p), s.Session.LocalToSquad(p)), 1e-3f);
                Assert.Less(Vector3.Distance(p, s.Session.SquadToLocal(s.Session.LocalToSquad(p))), 1e-3f);
            }

            Pose code = s.Session.LocalToSquad(ColocTestKit.CodeInJ());
            Assert.Less(Vector3.Distance(ColocTestKit.CodeInH().Position, code.Position), 1e-3f);
            Assert.Less(Vector3.Distance(ColocTestKit.CodeInJ().Position, s.Session.SquadToLocal(code).Position), 1e-3f);
        }

        [Test]
        public void QrSideIsKnownOnlyOnceTheHostHasSpoken()
        {
            // ADR 0011, point 3 : le nouveau joueur attend le premier échantillon de l'hôte avant
            // d'enregistrer l'image de référence, ARKit exigeant sa taille physique.
            var s = new ColocScenario { Latency = 0.2 };
            s.CodeSeen = false;
            s.Session.Start(s.Now);
            s.Run(5);
            Assert.AreEqual(0f, s.Session.QrSideMetres, "0,17 s : rien reçu");
            s.Link.Inbox.Enqueue(s.SampleAt(s.Now, ColocTestKit.CodeInH(), true, "intrus"));
            s.Run(1);
            Assert.AreEqual(0f, s.Session.QrSideMetres, "un autre joueur ne donne pas la taille");
            Assert.AreEqual(1, s.Session.InvalidSamples);
            s.Run(1);
            Assert.AreEqual(ColocScenario.QrSide, s.Session.QrSideMetres);
            Assert.AreEqual(ColocalizationStep.WaitingForCode, s.Session.Step);
        }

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
            s.RunSeconds(0.5);
            s.Inject(s.Now, s.SampleAt(s.Now - 0.8, stale));
            s.RunSeconds(1.0);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
            Assert.AreEqual(1, s.Session.UnpairedSamples);
            Assert.Less(s.ErrorAtFiveMetres(), 1e-3f);
        }

        [Test]
        public void SampleDatedInTheFutureIsDropped()
        {
            var s = new ColocScenario();
            Pose code = ColocTestKit.CodeInH();
            s.Session.Start(s.Now);
            s.RunSeconds(0.5);
            s.Inject(s.Now, s.SampleAt(s.Now + 1.0, new Pose(code.Position + new Vector3(0f, 0f, 0.2f), code.Rotation)));
            s.RunSeconds(1.5);
            Assert.AreEqual(1, s.Session.InvalidSamples);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
            Assert.Less(s.ErrorAtFiveMetres(), 1e-3f);
        }

        [Test]
        public void CodeOutOfViewOrMovingHostHoldsTheObservations()
        {
            bool still = true;
            var s = new ColocScenario { HostStillAt = _ => still };
            s.Session.Start(s.Now);
            s.CodeSeen = false;
            s.RunSeconds(0.3);
            Assert.AreEqual(ColocalizationStep.WaitingForCode, s.Session.Step);
            Assert.AreEqual(0, s.Session.Observations);

            s.CodeSeen = true;
            s.RunSeconds(0.7);
            int paired = s.Session.Observations;
            Assert.Greater(paired, 3);
            still = false;
            s.RunSeconds(0.3);
            Assert.AreEqual(ColocalizationStep.WaitingForStillHost, s.Session.Step);
            Assert.AreEqual(0, s.Session.Observations, "l'hôte a bougé : tout est à refaire");
            still = true;
            s.RunSeconds(1.5);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
        }

        [Test]
        public void SilentHostIsWaitedFor()
        {
            var s = new ColocScenario();
            s.Session.Start(s.Now);
            s.RunSeconds(0.6);
            int paired = s.Session.Observations;
            Assert.Greater(paired, 0);
            s.HostPublishes = false;
            s.RunSeconds(0.4);
            Assert.AreEqual(ColocalizationStep.Observing, s.Session.Step, "0,4 s sans nouvelle : encore valable");
            s.RunSeconds(0.3);
            Assert.AreEqual(0, s.Session.Observations);
            Assert.AreEqual(ColocalizationStep.WaitingForStillHost, s.Session.Step);
        }

        [Test]
        public void InconsistentWindowIsRejectedAndRetried()
        {
            // Pendant la première seconde, le nouveau joueur voit le code décalé de ±4 cm, une
            // image sur deux (en dixièmes de seconde) : la fenêtre dépasse 3 cm d'écart.
            var s = new ColocScenario { JoinerError = t => t < 1.2 ? new Vector3(((int)Math.Round(t * 10.0)) % 2 == 0 ? 0.04f : -0.04f, 0f, 0f) : Vector3.Zero };
            s.Session.Start(s.Now);
            s.RunSeconds(1.3);
            Assert.AreEqual(1, s.Session.RejectedWindows);
            Assert.AreNotEqual(ColocalizationStep.Aligned, s.Session.Step);
            s.RunSeconds(2.5);
            Assert.AreEqual(ColocalizationStep.Aligned, s.Session.Step);
            Assert.Less(s.ErrorAtFiveMetres(), 1e-3f);
        }
    }
}
