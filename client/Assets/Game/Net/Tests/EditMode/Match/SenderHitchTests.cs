using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Saccade de l'émetteur (coéquipier ou hôte) : <c>GameSimulation.Advance</c> abandonne le temps
    /// au-delà de 5 pas par appel, son <c>tick</c> prend alors du retard sur le temps réel. L'entité
    /// rendue doit repartir peu après la saccade, pas rester figée jusqu'à la fin du match.
    /// </summary>
    public sealed class SenderHitchTests
    {
        private const double Latency = 0.2;
        private const double Seconds = 30;
        private const double HitchAt = 5;

        /// <summary>Gel toléré au-delà de la saccade elle-même : prolongation, détection, retard de rendu.</summary>
        private const double ExtraFreeze = 1.0;

        [TestCase(1.0)]
        [TestCase(3.0)]
        public void TeammateResumesSoonAfterItsHitch(double hitch)
        {
            var teammates = new TeammateInterpolator();
            Run(Emit(hitch, 0), (m, local) => teammates.Add(Seated(m.Tick, m.X), local), local =>
                teammates.TrySample(2, local, out TeammateView v) ? v.Position.X : float.NaN, out float last, out double freeze);

            Assert.AreEqual(Seconds - Latency - Interpolation.DelaySeconds, last, 0.1, "position finale");
            Assert.LessOrEqual(freeze, hitch + ExtraFreeze, "gel le plus long");
        }

        [TestCase(1.0)]
        [TestCase(3.0)]
        public void RobotsResumeSoonAfterTheHostHitch(double hitch)
        {
            var robots = new RobotInterpolator();
            var views = new List<RobotView>();
            Run(Emit(hitch, 9000), (m, local) => robots.Add(Snapshot(m.Tick, m.X), local), local =>
                robots.Sample(local, views) == 1 ? views[0].Position.X : float.NaN, out float last, out double freeze);

            Assert.AreEqual(Seconds - Latency - Interpolation.DelaySeconds, last, 0.1, "position finale");
            Assert.LessOrEqual(freeze, hitch + ExtraFreeze, "gel le plus long");
        }

        [TestCase(-9)]
        [TestCase(9)]
        [TestCase(-60)]
        public void HostMigrationKeepsRobotsInPlaceThenFollowsTheNewHost(int newHostTicksAhead)
        {
            // L'hôte change à t = 10 s ; le nouvel hôte compte ses pas autrement que l'ancien
            // (±0,3 s : moins que SnapSeconds, l'horloge ne le verrait pas d'elle-même ; −2 s).
            var entities = new RemoteEntities();
            var views = new List<RobotView>();
            var sent = Emit(0, 9000).Select(m => m.Arrive - Latency < 10 ? m : (m.Arrive, (uint)(m.Tick + newHostTicksAhead), m.X)).ToList();
            bool migrated = false;
            Run(sent, (m, local) =>
            {
                if (!migrated && m.Arrive - Latency >= 10)
                {
                    migrated = true;
                    entities.Receive(new HostMigrationMessage { NewHostUserId = "b" }, local);
                }

                entities.Receive(new ServerFrameMessage { Tick = 1, Robots = Snapshot(m.Tick, m.X) }, local);
            }, local =>
            {
                int count = entities.Robots.Sample(local, views);
                Assert.IsTrue(count == 1 || local < 0.5, "le robot ne disparaît jamais (t = " + local + ")");
                if (local > 11)
                {
                    Assert.AreEqual(local - Latency - Interpolation.DelaySeconds, views[0].Position.X, 0.05, "retard normal peu après la migration (t = " + local + ")");
                }

                return count == 1 ? views[0].Position.X : float.NaN;
            }, out float last, out double freeze);

            Assert.IsTrue(migrated);
            Assert.AreEqual(Seconds - Latency - Interpolation.DelaySeconds, last, 0.1, "position finale");
            Assert.LessOrEqual(freeze, 0.5, "gel le plus long");
        }

        [Test]
        public void ServerFrameFeedsTeammatesBySeat()
        {
            var entities = new RemoteEntities();
            entities.Receive(new ServerFrameMessage { Players = new[] { Seated(3, 1) } }, 0);
            entities.Receive(new PickupClaimMessage(), 0);
            CollectionAssert.AreEquivalent(new uint[] { 2 }, entities.Teammates.Seats);
            Assert.AreEqual(0, entities.Robots.Count, "trame sans robots");
        }

        [Test]
        public void ClockRebasesQuicklyWhenEverySampleIsLate()
        {
            var clock = new RemoteClock();
            for (double t = 0; t < 2; t += 0.1)
            {
                clock.AddSample(t, t + Latency);
                clock.ToRemote(t + Latency);
            }

            int epoch = clock.Epoch;
            double lateBy = 0.25; // plus que le retard de rendu, moins que SnapSeconds
            double rebasedAt = double.NaN;
            for (double t = 2; t < 4; t += 0.1)
            {
                clock.AddSample(t - lateBy, t + Latency);
                if (clock.Epoch != epoch && double.IsNaN(rebasedAt))
                {
                    rebasedAt = t;
                }
            }

            Assert.AreEqual(epoch + 1, clock.Epoch, "une seule nouvelle base");
            Assert.LessOrEqual(rebasedAt - 2, RemoteClock.LateWindowSeconds + 0.11, "détecté vite");
            Assert.AreEqual(Latency + lateBy, clock.TargetOffset, 1e-9);
            Assert.AreEqual(4 - lateBy, clock.ToRemote(4 + Latency), 1e-9, "l'horloge recule une fois pour retrouver les instantanés");
        }

        /// <summary>Instantanés d'un émetteur qui marche à 1 m/s en X (temps réel), envoyés à 10 Hz.</summary>
        private static List<(double Arrive, uint Tick, float X)> Emit(double hitch, uint firstTick)
        {
            var sent = new List<(double, uint, float)>();
            uint tick = firstTick;
            double lastFrame = 0, nextSend = 0;
            for (int frame = 0; frame / 30.0 < Seconds; frame++)
            {
                double t = frame / 30.0;
                if (t > HitchAt && t < HitchAt + hitch)
                {
                    continue; // l'émetteur ne rend aucune image
                }

                // GameSimulation.Advance : au plus 5 pas par appel, le reste est abandonné.
                tick += (uint)Math.Min(5, Math.Round((t - lastFrame) * 30));
                lastFrame = t;
                if (t + 1e-9 >= nextSend)
                {
                    sent.Add((t + Latency, tick, (float)t));
                    nextSend = t + 0.1;
                }
            }

            return sent;
        }

        private static void Run(
            List<(double Arrive, uint Tick, float X)> sent, Action<(double Arrive, uint Tick, float X), double> add, Func<double, float> sample, out float last, out double freeze)
        {
            int next = 0;
            last = float.NaN;
            freeze = 0;
            double movedAt = 1;
            for (int frame = 0; frame / 60.0 < Seconds; frame++)
            {
                double local = frame / 60.0;
                for (; next < sent.Count && sent[next].Arrive <= local; next++)
                {
                    add(sent[next], sent[next].Arrive);
                }

                float x = sample(local);
                if (float.IsNaN(x) || local < 1)
                {
                    continue;
                }

                if (float.IsNaN(last) || Math.Abs(x - last) > 1e-4f)
                {
                    movedAt = local;
                }

                freeze = Math.Max(freeze, local - movedAt);
                last = x;
            }
        }

        private static SeatedPlayerState Seated(uint tick, float x) =>
            new SeatedPlayerState { Seat = 2, State = new PlayerStateMessage { Tick = tick, Position = new Vector3(x, 0, 0) } };

        private static CompactRobotSnapshotMessage Snapshot(uint tick, float x) => new CompactRobotSnapshotMessage
        {
            Tick = tick, Full = true, Robots = new[] { new CompactRobotPose { RobotId = 1, Position = new Vector3(x, 0, 0), State = RobotState.Advancing } },
        };
    }
}
