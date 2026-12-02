using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Côté réseau de la colocalisation (ADR 0011 et 0012) : envoi avec la taille du code et l'instant de la
    /// capture dans l'horloge du match, conversion à la réception par la même horloge.
    /// </summary>
    public sealed class ColocChannelTests
    {
        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;
        private ColocChannel _coloc;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(100);
            _socket = new FakeMatchSocket("hôte", "nouveau");
            _transport = new MatchTransport(_socket, _clock);
            _transport.JoinAsync("m1", true, CancellationToken.None).GetAwaiter().GetResult();
            _coloc = new ColocChannel(_transport, _clock, _transport.MatchClock);
        }

        [Test]
        public void HostSamplesCarryTheCaptureInstantInMatchTime()
        {
            Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.3f, 0, 0);
            Assert.IsFalse(_coloc.SendHostSample(Vector3.One, rotation, true, 0.12f, 99.95), "pas d'horloge du match sans ServerFrame");
            _socket.Receive(new ServerFrameMessage { Tick = 1500 }); // reçue à 100 s locales : match 100 s
            Assert.AreEqual(100.0, _transport.MatchTimeSeconds, 1e-9);

            Assert.IsTrue(_coloc.SendHostSample(new Vector3(0.5f, 1.2f, -2), rotation, true, 0.12f, 99.95));
            Assert.IsFalse(_coloc.SendHostSample(Vector3.Zero, rotation, true, 0.12f, 99.99), "moins de 100 ms après");
            _clock.Advance(0.1);
            Assert.IsTrue(_coloc.SendHostSample(Vector3.One, rotation, false, 0.12f, 100.05));

            var sent = _socket.SentMessages().Cast<ColocSampleMessage>().ToList();
            CollectionAssert.AreEqual(new long[] { 15, 15 }, _socket.Sent.Select(s => s.OpCode), "un événement : part tout de suite");
            Assert.AreEqual((0.12f, new Vector3(0.5f, 1.2f, -2), true), (sent[0].QrSideM, sent[0].QrPosition, sent[0].Still));
            Assert.AreEqual(99.95, sent[0].MatchTimeS, 1e-9, "instant de la capture, pas de l'envoi");
            Assert.AreEqual(100.05, sent[1].MatchTimeS, 1e-9);
            Assert.AreEqual(0UL, sent[0].ServerTimeMs, "remplie par le serveur");

            _socket.Drop();
            _clock.Advance(1);
            Assert.IsFalse(_coloc.SendHostSample(Vector3.One, rotation, true, 0.12f, 101), "hors connexion");
        }

        [Test]
        public void ReceivedSampleIsDatedByItsMatchTimeAndUndatedOnesAreIgnored()
        {
            _socket.Receive(new ServerFrameMessage { Tick = 3000 }); // match 200 s à 100 s locales
            _coloc.Receive(new ColocSampleMessage { QrSideM = 0.1f, ServerTimeMs = 5 }); // sans match_time_s
            _coloc.Receive(new PickupClaimMessage());
            Assert.IsFalse(_coloc.TryTakeHostSample(out _, out _), "échantillon sans match_time_s : ignoré");

            _coloc.Receive(new ColocSampleMessage { QrSideM = 0.12f, MatchTimeS = 199.9 });
            Assert.IsTrue(_coloc.TryTakeHostSample(out ColocSampleMessage last, out double local));
            Assert.AreEqual(99.9, local, 1e-9);
            Assert.AreEqual(0.12f, last.QrSideM);
            Assert.IsFalse(_coloc.TryTakeHostSample(out _, out _), "rien de nouveau depuis l'appel précédent");
        }

        /// <summary>
        /// ADR 0012 de bout en bout, sans réseau : l'hôte et le nouveau joueur capturent au même instant réel ;
        /// le serveur émet ses trames à 15 Hz avec 200 ms de latence minimale vers chacun, plus une gigue de
        /// 0 à 120 ms tirée pour chacun. Les deux dates de capture coïncident à la gigue résiduelle du filtre
        /// près ; avec des latences minimales différentes, l'écart est leur différence (résidu de l'ADR).
        /// </summary>
        [TestCase(0.2, 0.2, 0.0)]
        [TestCase(0.08, 0.2, 0.12)]
        public void HostAndNewcomerDateTheSameCaptureAlike(double hostLatency, double newcomerLatency, double expectedGap)
        {
            var random = new Random(12);
            var host = new MatchClock();
            var newcomer = new MatchClock();
            const double hostClockOrigin = 5000, newcomerClockOrigin = -30; // horloges locales sans rapport
            for (uint tick = 0; tick < 15 * 6; tick++)
            {
                double real = tick / MatchClock.TicksPerSecond;
                host.AddFrame(tick, hostClockOrigin + real + hostLatency + (0.12 * random.NextDouble()));
                newcomer.AddFrame(tick, newcomerClockOrigin + real + newcomerLatency + (0.12 * random.NextDouble()));
                if (tick >= 45) // après 3 s, l'estimation tient à chaque trame, pas seulement à la fin
                {
                    Assert.AreEqual(real - hostLatency, host.ToMatchSeconds(hostClockOrigin + real), 0.015, "tick " + tick);
                }
            }

            const double captureReal = 5.5;
            double hostDate = host.ToMatchSeconds(hostClockOrigin + captureReal);
            double newcomerDate = newcomer.ToMatchSeconds(newcomerClockOrigin + captureReal);
            Assert.AreEqual(expectedGap, hostDate - newcomerDate, 0.015, "écart entre les deux dates de la même capture");
            Assert.AreEqual(captureReal - hostLatency, hostDate, 0.015, "en retard de la latence minimale, sans la gigue");
        }

        [Test]
        public void MatchClockForgetsOldFramesAndRestartsWhenTheTickGoesBack()
        {
            var clock = new MatchClock();
            Assert.IsNaN(clock.ToMatchSeconds(10));
            clock.AddFrame(15, 10.30);  // décalage 9,30
            clock.AddFrame(30, 11.05);  // 9,05 : le plus petit
            clock.AddFrame(45, 12.40);  // 9,40 : arrivé en retard, ne change rien
            Assert.AreEqual(1.95, clock.ToMatchSeconds(11), 1e-9);
            clock.AddFrame(105, 16.25); // 9,25 ; les deux premiers sont sortis de la fenêtre de 4 s
            Assert.AreEqual(1.75, clock.ToMatchSeconds(11), 1e-9, "9,25 < 9,40, encore dans la fenêtre");
            clock.AddFrame(0, 17);      // autre match : tick revenu à 0
            Assert.AreEqual(0.5, clock.ToMatchSeconds(17.5), 1e-9);
            Assert.AreEqual(17.5, clock.ToLocalSeconds(0.5), 1e-9);
        }
    }
}
