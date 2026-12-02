using System;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Formes compactes de l'ADR 0008 : centimètres, centièmes de degré, visée sur un octet.</summary>
    public sealed class CompactTests
    {
        [TestCase(0f, 0)]
        [TestCase(1.234f, 123)]
        [TestCase(-1.236f, -124)]
        [TestCase(1e9f, 20000000)]
        [TestCase(float.NaN, 0)]
        public void Centimeters(float meters, int expected)
        {
            Assert.AreEqual(expected, Compact.ToCentimeters(meters));
        }

        [TestCase(0.0, 0)]
        [TestCase(90.0, 9000)]
        [TestCase(-90.0, -9000)]
        [TestCase(180.0, 18000)]
        [TestCase(-180.0, 18000)]
        [TestCase(270.0, -9000)]
        [TestCase(-450.0, -9000)]
        [TestCase(179.996, 18000)]
        public void CentidegreesStayInOneHalfOpenTurn(double degrees, int expected)
        {
            Assert.AreEqual(expected, Compact.ToCentidegrees((float)(degrees * Math.PI / 180)));
        }

        [TestCase(-0.5f, 0u)]
        [TestCase(0.5f, 128u)]
        [TestCase(1f, 255u)]
        [TestCase(3f, 255u)]
        [TestCase(float.NaN, 0u)]
        public void AimByte(float progress, uint expected)
        {
            Assert.AreEqual(expected, Compact.ToAimByte(progress));
        }

        [TestCase(0u, 0f)]
        [TestCase(255u, 1f)]
        [TestCase(300u, 1f)]
        public void AimFromByteIsBounded(uint aim, float expected)
        {
            Assert.AreEqual(expected, Compact.FromAimByte(aim), 1e-7f);
        }

        [Test]
        public void CompactPoseRoundTripIsWithinItsQuantum()
        {
            var random = new Random(8);
            for (int i = 0; i < 500; i++)
            {
                var pose = new RobotPoseData
                {
                    RobotId = (uint)i,
                    Position = new Vector3(Next(random, 30), Next(random, 3), Next(random, 30)),
                    Yaw = Next(random, 10),
                    State = RobotState.Advancing,
                    AimProgress = (float)random.NextDouble(),
                };
                CompactRobotPoseData compact = Compact.FromPose(pose, (uint)(i % 5));
                var message = new CompactRobotSnapshotMessage { Tick = 1, Robots = new[] { compact } };

                Assert.IsTrue(MatchCodec.TryDecode(18, MatchCodec.Encode(message), out IMatchMessage m));
                CompactRobotPoseData read = ((CompactRobotSnapshotMessage)m).Robots[0];
                Assert.Less(Vector3.Distance(pose.Position, Compact.Position(read)), 0.0087f, "5 mm par axe au plus");
                float yawError = (float)Math.IEEERemainder(pose.Yaw - Compact.FromCentidegrees(read.YawCdeg), 2 * Math.PI);
                Assert.Less(Math.Abs(yawError), 1e-4f);
                Assert.AreEqual(pose.AimProgress, Compact.FromAimByte(read.AimProgress), 0.5f / 255 + 1e-6f);
                Assert.AreEqual(compact.TargetSeat, read.TargetSeat);
                Assert.AreEqual((compact.XCm, compact.YCm, compact.ZCm, compact.YawCdeg), (read.XCm, read.YCm, read.ZCm, read.YawCdeg), "entiers relus à l'identique");
            }
        }

        [Test]
        public void ServerFrameCarriesSeatAndCover()
        {
            Assert.IsTrue(MatchCodec.TryDecode(17, MatchCodecVectorTests.Bytes(nameof(MatchVectors.ServerFrame)), out IMatchMessage m));
            var frame = (ServerFrameMessage)m;
            Assert.AreEqual(90u, frame.Tick);
            Assert.AreEqual(2u, frame.Players[0].Seat);
            Assert.IsTrue(frame.Players[0].InCover);
            Assert.AreEqual(1.5f, frame.Players[0].Position.Y);
            Assert.IsFalse(frame.Robots.Full);
            Assert.AreEqual(1, frame.Robots.Robots[0].XCm);
            Assert.AreEqual(0.01f, Compact.Position(frame.Robots.Robots[0]).X, 1e-7f);
        }

        [Test]
        public void FrameWithoutRobotsHasNullRobots()
        {
            byte[] bytes = MatchCodec.Encode(new ServerFrameMessage { Tick = 3 });
            Assert.IsTrue(MatchCodec.TryDecode(17, bytes, out IMatchMessage m));
            Assert.IsNull(((ServerFrameMessage)m).Robots);
            Assert.IsEmpty(((ServerFrameMessage)m).Players);
        }

        [Test]
        public void ApplyingTheVariationGivesBackTheNextPoseExactly()
        {
            var random = new Random(3);
            CompactRobotPoseData Pose() => new CompactRobotPoseData
            {
                RobotId = 9, XCm = random.Next(-2000, 2000), YCm = random.Next(-50, 300), ZCm = random.Next(-2000, 2000),
                YawCdeg = random.Next(-17999, 18001), State = (RobotState)random.Next(7), TargetSeat = (uint)random.Next(5), AimProgress = (uint)random.Next(256),
            };
            CompactRobotPoseData current = Pose();
            for (int i = 0; i < 2000; i++)
            {
                CompactRobotPoseData next = random.Next(4) == 0 ? Compact.Copy(current) : Pose();
                RobotDeltaData d = Compact.Between(current, next);
                CompactRobotPoseData rebuilt = d == null ? current : Compact.Apply(current, d);
                Assert.AreEqual(
                    (next.XCm, next.YCm, next.ZCm, next.YawCdeg, next.State, next.TargetSeat, next.AimProgress),
                    (rebuilt.XCm, rebuilt.YCm, rebuilt.ZCm, rebuilt.YawCdeg, rebuilt.State, rebuilt.TargetSeat, rebuilt.AimProgress));
                Assert.AreEqual(d == null, next.XCm == current.XCm && next.YawCdeg == current.YawCdeg && next.State == current.State
                    && next.YCm == current.YCm && next.ZCm == current.ZCm && next.TargetSeat == current.TargetSeat && next.AimProgress == current.AimProgress);
                current = next;
            }
        }

        [TestCase(0f, 0f)]
        [TestCase(1.2f, 0.3f)]
        [TestCase(-3f, -1.2f)]
        public void YawAndPitchRoundTrip(float yaw, float pitch)
        {
            (int y, int p) = Compact.YawPitch(Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0));
            Assert.AreEqual(Compact.ToCentidegrees(yaw), y, 1);
            Assert.AreEqual(Compact.ToCentidegrees(pitch), p, 1);
            Assert.AreEqual((0, 0), Compact.YawPitch(default), "rotation nulle : identité");
        }

        private static float Next(Random random, float range) => (float)((random.NextDouble() * 2 - 1) * range);
    }
}
