using System;
using System.Linq;
using System.Numerics;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    public sealed class PoseTrackTests
    {
        [Test]
        public void InterpolatesPositionLinearly()
        {
            PoseTrack<int> track = Track((0, 0f), (1, 10f));
            Assert.AreEqual(2.5f, Sample(track, 0.25).Position.X, 1e-5f);
            Assert.AreEqual(0, Sample(track, 0.99).Payload, "données discrètes du dernier instantané antérieur");
            Assert.AreEqual(1, Sample(track, 1).Payload);
        }

        [TestCase(170, -170, 180)]
        [TestCase(-170, 170, 180)]
        [TestCase(10, -10, 0)]
        [TestCase(350, 20, 5)]
        public void YawTakesTheShortestWay(float fromDeg, float toDeg, float middleDeg)
        {
            var track = new PoseTrack<int>();
            track.Add(0, Vector3.Zero, Interpolation.FromYaw(Rad(fromDeg)), 0);
            track.Add(1, Vector3.Zero, Interpolation.FromYaw(Rad(toDeg)), 1);
            Assert.IsTrue(track.TrySample(0.5, out TrackPose<int> pose));
            float error = (float)Math.IEEERemainder(Interpolation.ToYaw(pose.Rotation) - Rad(middleDeg), 2 * Math.PI);
            Assert.AreEqual(0f, error, 1e-4f);
        }

        [Test]
        public void YawIsExtrapolatedLikeThePosition()
        {
            // 180°/s : sans prolongation du lacet, la rotation sautait de 9° à chaque instantané en retard de 50 ms.
            var track = new PoseTrack<int>();
            track.Add(0, Vector3.Zero, Interpolation.FromYaw(Rad(170)), 0);
            track.Add(0.1, new Vector3(0.1f, 0, 0), Interpolation.FromYaw(Rad(-172)), 1); // +18°, par-delà ±180°
            Assert.IsTrue(track.TrySample(0.15, out TrackPose<int> ahead));
            Assert.AreEqual(0.15f, ahead.Position.X, 1e-5f);
            Assert.AreEqual(Rad(-163), Interpolation.ToYaw(ahead.Rotation), 1e-4f);

            track.Add(0.2, new Vector3(0.2f, 0, 0), Interpolation.FromYaw(Rad(-154)), 2);
            Assert.IsTrue(track.TrySample(0.15 + (1.0 / 60), out TrackPose<int> next));
            Assert.AreEqual(Rad(-160), Interpolation.ToYaw(next.Rotation), 1e-4f, "pas de saut à l'arrivée de l'instantané");

            Assert.IsTrue(track.TrySample(10, out TrackPose<int> frozen));
            Assert.AreEqual(Rad(-154 + 18), Interpolation.ToYaw(frozen.Rotation), 1e-4f, "prolongé pendant MaxExtrapolationSeconds seulement");
        }

        [Test]
        public void HoldsTheFirstPoseBeforeTheFirstSnapshot()
        {
            PoseTrack<int> track = Track((5, 3f), (6, 4f));
            TrackPose<int> pose = Sample(track, 1);
            Assert.AreEqual(3f, pose.Position.X);
            Assert.IsFalse(pose.Extrapolated);
        }

        [Test]
        public void ExtrapolatesBrieflyThenFreezes()
        {
            PoseTrack<int> track = Track((0, 0f), (0.1, 1f));
            Assert.AreEqual(1.5f, Sample(track, 0.15).Position.X, 1e-4f);
            TrackPose<int> limit = Sample(track, 0.2);
            Assert.AreEqual(2f, limit.Position.X, 1e-4f, "0,1 s à 10 m/s (ADR 0010, point 8)");
            Assert.IsTrue(limit.Extrapolated);
            Assert.AreEqual(2f, Sample(track, 0.3).Position.X, 1e-4f, "gelé au-delà de 100 ms");
            Assert.AreEqual(2f, Sample(track, 5).Position.X, 1e-4f, "gelé");
        }

        [Test]
        public void SingleSnapshotIsHeldNotExtrapolated()
        {
            PoseTrack<int> track = Track((0, 7f));
            Assert.AreEqual(7f, Sample(track, 3).Position.X);
        }

        [Test]
        public void DuplicatesAndAlreadyRenderedSnapshotsAreIgnored()
        {
            PoseTrack<int> track = Track((0, 0f), (1, 1f));
            Assert.IsFalse(track.Add(1, new Vector3(99, 0, 0), Quaternion.Identity, 9), "double");
            Sample(track, 0.5);
            Assert.IsFalse(track.Add(0.4, new Vector3(-99, 0, 0), Quaternion.Identity, 9), "déjà dépassé par le rendu");
            Assert.IsFalse(track.Add(double.NaN, Vector3.Zero, Quaternion.Identity, 9));
            Assert.AreEqual(0.6f, Sample(track, 0.6).Position.X, 1e-5f);
        }

        [Test]
        public void LateSnapshotStillAheadOfRenderingIsUsed()
        {
            PoseTrack<int> track = Track((0, 0f), (0.2, 2f));
            Assert.IsTrue(track.Add(0.1, new Vector3(5, 0, 0), Quaternion.Identity, 1));
            Assert.AreEqual(5f, Sample(track, 0.1).Position.X, 1e-5f);
        }

        [Test]
        public void ShuffledDuplicatedArrivalsNeverMoveBackward()
        {
            // Mouvement monotone en X ; instantanés reçus mélangés, doublés, et rendus au fil de l'eau.
            var random = new Random(3);
            double[] times = Enumerable.Range(0, 200).Select(i => i * 0.1).ToArray();
            var arrivals = times.Concat(times.Where(_ => random.NextDouble() < 0.2))
                .Select(t => (Time: t, Arrive: t + 0.2 + (0.25 * random.NextDouble()))).OrderBy(a => a.Arrive).ToList();
            var track = new PoseTrack<int>();
            float previous = float.NegativeInfinity;
            int next = 0;
            for (double local = 0; local < 21; local += 1.0 / 60)
            {
                while (next < arrivals.Count && arrivals[next].Arrive <= local)
                {
                    track.Add(arrivals[next].Time, new Vector3((float)arrivals[next].Time, 0, 0), Quaternion.Identity, 0);
                    next++;
                }

                if (track.TrySample(local - 0.35, out TrackPose<int> pose))
                {
                    Assert.GreaterOrEqual(pose.Position.X, previous - 1e-5f, "à t = " + local);
                    previous = pose.Position.X;
                }
            }
        }

        [Test]
        public void HoldRepeatsTheLastPose()
        {
            PoseTrack<int> track = Track((0, 0f), (0.1, 1f));
            Assert.IsTrue(track.Hold(0.2));
            Assert.IsFalse(track.Hold(0.2));
            Assert.AreEqual(1f, Sample(track, 0.3).Position.X, 1e-5f, "arrêté : vitesse nulle, pas d'extrapolation");
            Assert.IsFalse(new PoseTrack<int>().Hold(1));
        }

        [Test]
        public void ZeroRotationIsStoredAsIdentity()
        {
            var track = new PoseTrack<int>();
            track.Add(0, Vector3.Zero, default, 0);
            Assert.AreEqual(Quaternion.Identity, Sample(track, 0).Rotation);
        }

        private static float Rad(float degrees) => (float)(degrees * Math.PI / 180);

        private static PoseTrack<int> Track(params (double Time, float X)[] samples)
        {
            var track = new PoseTrack<int>();
            for (int i = 0; i < samples.Length; i++)
            {
                track.Add(samples[i].Time, new Vector3(samples[i].X, 0, 0), Quaternion.Identity, i);
            }

            return track;
        }

        private static TrackPose<int> Sample(PoseTrack<int> track, double time)
        {
            Assert.IsTrue(track.TrySample(time, out TrackPose<int> pose));
            return pose;
        }
    }
}
