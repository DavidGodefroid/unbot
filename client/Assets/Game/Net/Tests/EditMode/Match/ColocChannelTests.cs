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
    /// <summary>Côté réseau de la colocalisation (ADR 0011) : envoi avec la taille du code, date du serveur convertie.</summary>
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
            _coloc = new ColocChannel(_transport, _clock);
        }

        [Test]
        public void HostSamplesLeaveImmediatelyWithTheCodeSideAtTenHertzAtMost()
        {
            Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.3f, 0, 0);
            Assert.IsTrue(_coloc.SendHostSample(new Vector3(0.5f, 1.2f, -2), rotation, true, 0.12f));
            Assert.IsFalse(_coloc.SendHostSample(Vector3.Zero, rotation, true, 0.12f), "moins de 100 ms après");
            _clock.Advance(0.1);
            Assert.IsTrue(_coloc.SendHostSample(Vector3.One, rotation, false, 0.12f));

            var sent = _socket.SentMessages().Cast<ColocSampleMessage>().ToList();
            CollectionAssert.AreEqual(new long[] { 15, 15 }, _socket.Sent.Select(s => s.OpCode), "un événement : part tout de suite");
            Assert.AreEqual(0.12f, sent[0].QrSideM);
            Assert.AreEqual((new Vector3(0.5f, 1.2f, -2), true), (sent[0].QrPosition, sent[0].Still));
            Assert.AreEqual(0UL, sent[0].ServerTimeMs, "remplie par le serveur");

            _socket.Drop();
            _clock.Advance(1);
            Assert.IsFalse(_coloc.SendHostSample(Vector3.One, rotation, true, 0.12f), "hors connexion");
        }

        [Test]
        public void ServerTimeIsConvertedWithTheSmallestDelayDespiteJitter()
        {
            // Horloge du serveur = horloge locale + 1 000 000 s ; latence de descente 80 ms + gigue de 0 à 120 ms.
            var random = new Random(4);
            const double offset = -1_000_000;
            for (int i = 0; i < 40; i++)
            {
                double sentLocal = 100 + (0.1 * i);
                var sample = new ColocSampleMessage { ServerTimeMs = (ulong)Math.Round((sentLocal - offset) * 1000), QrSideM = 0.12f };
                _coloc.Receive(sample, sentLocal + 0.08 + (0.12 * random.NextDouble()));
            }

            Assert.IsTrue(_coloc.TryTakeHostSample(out ColocSampleMessage last, out double local));
            Assert.AreEqual(100 + 3.9 + 0.08, local, 0.01, "date d'émission + latence minimale, sans la gigue");
            Assert.AreEqual(0.12f, last.QrSideM);
            Assert.IsFalse(_coloc.TryTakeHostSample(out _, out _), "rien de nouveau depuis l'appel précédent");
        }

        [Test]
        public void EstimateForgetsOldSamplesAndIgnoresUndatedOnes()
        {
            var estimate = new ServerTimeEstimate();
            Assert.IsNaN(estimate.ToLocalSeconds(1000));
            estimate.AddSample(1000, 10.05); // décalage 9,05
            estimate.AddSample(2000, 11.30); // 9,30
            Assert.AreEqual(9.05, estimate.OffsetSeconds, 1e-9);
            estimate.AddSample(7000, 16.25); // 9,25 ; le premier est sorti de la fenêtre de 4 s
            Assert.AreEqual(9.25, estimate.OffsetSeconds, 1e-9);
            Assert.AreEqual(17.25, estimate.ToLocalSeconds(8000), 1e-9);

            _coloc.Receive(new ColocSampleMessage { QrSideM = 0.1f }, 5);
            _coloc.Receive(new PickupClaimMessage(), 5);
            Assert.IsFalse(_coloc.TryTakeHostSample(out _, out _), "échantillon sans date du serveur : ignoré");
        }
    }
}
