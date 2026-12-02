using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    public sealed class RemoteClockTests
    {
        private const double Frame = 1.0 / 60;

        /// <summary>L'horloge de l'émetteur a 1 234,5 s d'avance sur la locale.</summary>
        private const double TrueOffset = -1234.5;

        [Test]
        public void NoEstimateBeforeTheFirstMessage()
        {
            var clock = new RemoteClock();
            Assert.IsFalse(clock.HasEstimate);
            Assert.IsNaN(clock.ToRemote(10));
        }

        [Test]
        public void ConstantLatencyGivesTheSenderClockMinusThatLatency()
        {
            var clock = new RemoteClock();
            for (int i = 0; i < 20; i++)
            {
                double sentRemote = i * 0.1;
                clock.AddSample(sentRemote, sentRemote + TrueOffset + 0.2);
            }

            double local = 19 * 0.1 + TrueOffset + 0.2;
            Assert.AreEqual(19 * 0.1, clock.ToRemote(local), 1e-9);
            Assert.AreEqual(TrueOffset + 0.2, clock.TargetOffset, 1e-9);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void TwoHundredMillisecondsWithJitterLossAndReordering(int seed)
        {
            var run = Simulate(seed, seconds: 30, latency: 0.2, jitter: 0.1, spikeChance: 0.1, lossChance: 0.1);

            // La gigue n'ajoute que du retard : le minimum retrouve la latence de base à 20 ms près.
            foreach ((double local, double offset) in run.Offsets.Where(o => o.Local > 1))
            {
                Assert.AreEqual(TrueOffset + 0.2, offset, 0.02, "à t = " + local);
            }

            AssertSmoothAndMonotonic(run.Remote);
        }

        [Test]
        public void FollowsADriftingClock()
        {
            // 500 ppm, dix fois la dérive d'un quartz ordinaire.
            var run = Simulate(4, seconds: 120, latency: 0.2, jitter: 0.08, spikeChance: 0, lossChance: 0, drift: 5e-4);
            foreach ((double local, double remote) in run.Remote.Where(r => r.Local > 5))
            {
                double truth = (local - 0.2 - TrueOffset) * (1 + 5e-4);
                Assert.AreEqual(truth, remote, 0.025, "à t = " + local);
            }

            AssertSmoothAndMonotonic(run.Remote);
        }

        [Test]
        public void SlowerNetworkSlowsTheClockWithoutGoingBack()
        {
            // La route change à t = 5 s : la latence passe de 50 à 150 ms, moins que le retard de
            // rendu : les instantanés arrivent encore avant la date rendue.
            var run = Simulate(5, seconds: 20, latency: 0.05, jitter: 0, spikeChance: 0, lossChance: 0, slowerAfter: 5, slowerBy: 0.1);

            AssertSmoothAndMonotonic(run.Remote);
            (double local, double remote) = run.Remote.Last();
            Assert.AreEqual(local - 0.15, remote + TrueOffset, 0.001, "la nouvelle latence est rattrapée");
        }

        [Test]
        public void MuchSlowerNetworkStartsANewBaseQuickly()
        {
            // La latence passe de 50 à 250 ms : plus que le retard de rendu. Glisser à 5 % laisserait
            // les instantanés derrière la date rendue pendant des secondes : l'horloge recule une fois.
            var run = Simulate(5, seconds: 20, latency: 0.05, jitter: 0, spikeChance: 0, lossChance: 0, slowerAfter: 5, slowerBy: 0.2);

            Assert.AreEqual(1, run.Epochs, "une seule nouvelle base");
            foreach ((double local, double remote) in run.Remote.Where(r => r.Local > 5 + 0.25 + RemoteClock.LateWindowSeconds + 0.1))
            {
                Assert.AreEqual(local - 0.25, remote + TrueOffset, 0.001, "nouvelle latence appliquée d'un coup (t = " + local + ")");
            }

            AssertSmoothAndMonotonic(run.Remote.Where(r => r.Local < 5.25).ToList());
            AssertSmoothAndMonotonic(run.Remote.Where(r => r.Local > 6).ToList());
        }

        [Test]
        public void RestartedSenderClockResetsTheEstimate()
        {
            var clock = new RemoteClock();
            clock.AddSample(500, 10);
            Assert.AreEqual(500, clock.ToRemote(10), 1e-9);

            clock.AddSample(3, 11); // nouvel hôte : son horloge part de zéro
            Assert.AreEqual(3, clock.ToRemote(11), 1e-9);
        }

        [Test]
        public void ReorderedMessagesDoNotReset()
        {
            var clock = new RemoteClock();
            clock.AddSample(10.3, 20.5);
            clock.AddSample(10.1, 20.6); // parti avant, arrivé après
            Assert.AreEqual(20.5 - 10.3, clock.TargetOffset, 1e-9);
        }

        [Test]
        public void NonFiniteSamplesAreIgnored()
        {
            var clock = new RemoteClock();
            clock.AddSample(double.NaN, 1);
            clock.AddSample(1, double.PositiveInfinity);
            Assert.IsFalse(clock.HasEstimate);
        }

        private static void AssertSmoothAndMonotonic(List<(double Local, double Remote)> remote)
        {
            var valid = remote.Where(r => !double.IsNaN(r.Remote)).ToList();
            for (int i = 1; i < valid.Count; i++)
            {
                double dLocal = valid[i].Local - valid[i - 1].Local;
                double dRemote = valid[i].Remote - valid[i - 1].Remote;
                Assert.GreaterOrEqual(dRemote, 0, "l'horloge estimée ne recule jamais (t = " + valid[i].Local + ")");
                if (valid[i].Local > 1)
                {
                    Assert.AreEqual(1, dRemote / dLocal, RemoteClock.MaxSlewRate + 1e-6, "pas de saut (t = " + valid[i].Local + ")");
                }
            }
        }

        /// <summary>Un émetteur à 10 Hz derrière un réseau à latence variable, lu à 60 images par seconde.</summary>
        private static Run Simulate(
            int seed, double seconds, double latency, double jitter, double spikeChance, double lossChance, double drift = 0, double slowerAfter = double.PositiveInfinity, double slowerBy = 0)
        {
            var random = new Random(seed);
            var arrivals = new List<(double Arrive, double Stamp)>();
            for (double sent = 0; sent < seconds; sent += 0.1)
            {
                if (random.NextDouble() < lossChance)
                {
                    continue;
                }

                double delay = (sent < slowerAfter ? latency : latency + slowerBy) + jitter * random.NextDouble() + (random.NextDouble() < spikeChance ? 0.3 : 0);
                double stamp = (sent - TrueOffset) * (1 + drift);
                arrivals.Add((sent + delay, stamp));
            }

            arrivals.Sort((a, b) => a.Arrive.CompareTo(b.Arrive)); // désordre : l'ordre d'arrivée, pas d'envoi
            var clock = new RemoteClock();
            var run = new Run();
            int next = 0;
            for (double local = 0; local < seconds; local += Frame)
            {
                // Les messages arrivent entre deux images, à leur date exacte.
                while (next < arrivals.Count && arrivals[next].Arrive <= local)
                {
                    clock.AddSample(arrivals[next].Stamp, arrivals[next].Arrive);
                    run.Offsets.Add((arrivals[next].Arrive, clock.TargetOffset));
                    next++;
                }

                run.Remote.Add((local, clock.ToRemote(local)));
            }

            run.Epochs = clock.Epoch;
            return run;
        }

        private sealed class Run
        {
            public List<(double Local, double Offset)> Offsets { get; } = new List<(double, double)>();

            public List<(double Local, double Remote)> Remote { get; } = new List<(double, double)>();

            /// <summary>Nouvelles bases au cours de la simulation.</summary>
            public int Epochs { get; set; }
        }
    }
}
