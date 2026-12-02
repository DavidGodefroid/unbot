using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    public sealed class InterpolatorTests
    {
        private const double Frame = 1.0 / 60;

        /// <summary>Horloge de l'hôte : 1 000 s d'avance sur la locale.</summary>
        private const double HostAhead = 1000;

        // À 10 Hz, l'instantané suivant peut arriver 100 ms + gigue après le précédent : un retard
        // de 150 ms couvre 50 ms de gigue sans extrapoler. Au-delà, la pose est prolongée (exacte
        // à vitesse constante) sur une fraction des images.
        [TestCase(1, 0.04, 0.0)]
        [TestCase(2, 0.04, 0.0)]
        [TestCase(3, 0.1, 0.25)]
        [TestCase(4, 0.1, 0.25)]
        public void MovingRobotIsSmoothAndOnTimeAt200MillisecondsWithJitter(int seed, double jitter, double maxExtrapolatedShare)
        {
            // Un robot à 1 m/s en X, un autre immobile. L'hôte envoie à 10 Hz les robots changés,
            // tous chaque seconde ; latence 200 ms plus la gigue, 5 % de trames en double.
            var random = new Random(seed);
            var frames = new List<(double Arrive, CompactRobotSnapshotMessage Frame)>();
            for (int tick = 0; tick < 30 * 20; tick += 3)
            {
                double sent = tick / 30.0;
                bool full = tick % 30 == 0;
                var robots = new List<CompactRobotPose> { Pose(1, (float)sent) };
                if (full)
                {
                    robots.Add(Pose(2, 5));
                }

                var frame = new CompactRobotSnapshotMessage { Tick = (uint)(tick + (30 * HostAhead)), Robots = robots, Full = full };
                double arrive = sent + 0.2 + (jitter * random.NextDouble());
                frames.Add((arrive, frame));
                if (random.NextDouble() < 0.05)
                {
                    frames.Add((arrive + 0.05, frame));
                }
            }

            frames.Sort((a, b) => a.Arrive.CompareTo(b.Arrive));
            var interpolator = new RobotInterpolator();
            var views = new List<RobotView>();
            float previous = float.NegativeInfinity;
            int next = 0, rendered = 0, extrapolated = 0;
            foreach (double local in Frames(20))
            {
                // Les trames arrivent entre deux images, à leur date exacte.
                for (; next < frames.Count && frames[next].Arrive <= local; next++)
                {
                    interpolator.Add(frames[next].Frame, frames[next].Arrive);
                }

                if (interpolator.Sample(local, views) == 0)
                {
                    continue;
                }

                RobotView moving = views.Single(v => v.Data.RobotId == 1);
                Assert.GreaterOrEqual(moving.Position.X, previous, "jamais en arrière (t = " + local + ")");
                previous = moving.Position.X;
                if (local > 2)
                {
                    // Retard = latence minimale + 150 ms : 0,35 s plus la plus petite gigue, donc autant de mètres.
                    double lag = local - moving.Position.X;
                    Assert.AreEqual(0.35, lag, 0.03, "t = " + local);
                    rendered++;
                    extrapolated += moving.Extrapolated ? 1 : 0;
                    Assert.AreEqual(new Vector3(5, 0, 0), views.Single(v => v.Data.RobotId == 2).Position, "immobile : absent des trames partielles");
                }
            }

            Assert.LessOrEqual((double)extrapolated / rendered, maxExtrapolatedShare);
        }

        [Test]
        public void LostFramesExtrapolateThenFreezeThenResumeForward()
        {
            var interpolator = new RobotInterpolator();
            var views = new List<RobotView>();
            float previous = float.NegativeInfinity;
            foreach (double local in Frames(6))
            {
                // Une trame toutes les 100 ms, sauf entre 2 et 3 s (coupure), arrivée 200 ms après.
                double sent = local - 0.2;
                if (sent >= 0 && Math.Abs((sent * 10) - Math.Round(sent * 10)) < 1e-6 && (sent < 2 || sent > 3))
                {
                    interpolator.Add(new CompactRobotSnapshotMessage { Tick = (uint)Math.Round(sent * 30), Robots = new[] { Pose(1, (float)sent) } }, local);
                }

                if (interpolator.Sample(local, views) == 1)
                {
                    Assert.GreaterOrEqual(views[0].Position.X, previous - 1e-4f, "t = " + local);
                    previous = views[0].Position.X;
                    if (local > 2.8 && local < 3.2)
                    {
                        Assert.IsTrue(views[0].Extrapolated);
                        Assert.LessOrEqual(views[0].Position.X, 2f + PoseTrack<int>.MaxExtrapolationSeconds + 1e-3f, "gelé après 0,2 s");
                    }
                }
            }

            Assert.Greater(previous, 5f, "reprend après la coupure");
        }

        [Test]
        public void FullFrameRemovesAbsentRobots()
        {
            var interpolator = new RobotInterpolator();
            interpolator.Add(new CompactRobotSnapshotMessage { Tick = 0, Robots = new[] { Pose(1, 0), Pose(2, 0) }, Full = true }, 0);
            interpolator.Add(new CompactRobotSnapshotMessage { Tick = 3, Robots = new[] { Pose(1, 0) } }, 0.1);
            Assert.AreEqual(2, interpolator.Count, "trame partielle : le robot 2 n'a pas bougé");
            interpolator.Add(new CompactRobotSnapshotMessage { Tick = 6, Robots = new[] { Pose(1, 0) }, Full = true }, 0.2);
            Assert.AreEqual(1, interpolator.Count);
        }

        [Test]
        public void NewHostClockStartsAFreshTimeline()
        {
            var interpolator = new RobotInterpolator();
            var views = new List<RobotView>();
            interpolator.Add(new CompactRobotSnapshotMessage { Tick = 9000, Robots = new[] { Pose(1, 1) }, Full = true }, 10);
            Assert.AreEqual(1, interpolator.Sample(10, views));

            // Le nouvel hôte compte ses pas depuis son propre démarrage.
            interpolator.Add(new CompactRobotSnapshotMessage { Tick = 30, Robots = new[] { Pose(3, 7) }, Full = true }, 11);
            Assert.AreEqual(1, interpolator.Sample(11, views));
            Assert.AreEqual(3u, views[0].Data.RobotId);
            Assert.AreEqual(7f, views[0].Position.X);

            interpolator.Reset();
            Assert.AreEqual(0, interpolator.Sample(12, views));
        }

        [Test]
        public void TeammatesHaveTheirOwnClocksAndIgnoreRepeatedStates()
        {
            var teammates = new TeammateInterpolator();
            foreach (double local in Frames(3))
            {
                if (Math.Abs((local * 10) - Math.Round(local * 10)) < 1e-6)
                {
                    int step = (int)Math.Round(local * 10);
                    // Le siège 2 a démarré 500 s plus tôt que le siège 3 ; ServerFrame répète
                    // l'état du siège 3 deux trames sur trois (pas de nouvel état reçu).
                    teammates.Add(Seated(2, (uint)(15000 + (3 * step)), (float)local), local);
                    int stale = step - (step % 3);
                    teammates.Add(Seated(3, (uint)(3 * stale), (float)stale / 10), local);
                }
            }

            Assert.IsTrue(teammates.TrySample(2, 3, out TeammateView two));
            Assert.IsTrue(teammates.TrySample(3, 3, out TeammateView three));
            Assert.AreEqual(3 - Interpolation.DelaySeconds, two.Position.X, 0.11);
            Assert.AreEqual(2u, two.State.Seat);
            Assert.AreEqual(3 - Interpolation.DelaySeconds, three.Position.X, 0.11, "états répétés ignorés : pas d'arrêt apparent");
            CollectionAssert.AreEquivalent(new uint[] { 2, 3 }, teammates.Seats);

            Assert.IsTrue(teammates.Remove(3));
            Assert.IsFalse(teammates.TrySample(3, 3, out _));
            teammates.Add(Seated(0, 1, 0), 3);
            CollectionAssert.AreEquivalent(new uint[] { 2 }, teammates.Seats, "siège 0 : aucun joueur");
        }

        [TestCase(0f)]
        [TestCase(1.5f)]
        [TestCase(-3.1f)]
        [TestCase(3.14159f)]
        public void YawConversionsRoundTrip(float yaw)
        {
            Assert.AreEqual(yaw, Interpolation.ToYaw(Interpolation.FromYaw(yaw)), 1e-5f);
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, Interpolation.FromYaw(yaw));
            Assert.AreEqual(Math.Sin(yaw), forward.X, 1e-5, "avant du robot : (sin lacet, 0, cos lacet)");
        }

        private static CompactRobotPose Pose(uint id, float x) => new CompactRobotPose { RobotId = id, Position = new Vector3(x, 0, 0), State = RobotState.Advancing };

        private static SeatedPlayerState Seated(uint seat, uint tick, float x) =>
            new SeatedPlayerState { Seat = seat, State = new PlayerStateMessage { Tick = tick, Position = new Vector3(x, 0, 0) } };

        private static IEnumerable<double> Frames(double seconds)
        {
            for (int i = 0; i < seconds * 60; i++)
            {
                yield return i * Frame;
            }
        }
    }
}
