using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Formes envoyées de l'ADR 0008 : couverture, robots compacts par différence, sièges.</summary>
    public sealed class MatchTransportOutgoingTests
    {
        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(10);
            _socket = new FakeMatchSocket("moi", "autre");
            _transport = new MatchTransport(_socket, _clock);
            _transport.JoinAsync("m1", true, CancellationToken.None).GetAwaiter().GetResult();
        }

        [Test]
        public void PlayerStateCarriesTheDeclaredCover()
        {
            _transport.LocalInCover = true;
            _transport.Send(new PlayerStateMessage());
            StringAssert.EndsWith("3001", HexBytes.Hex(_socket.Sent[0].Payload), "champ 6, in_cover = vrai");

            _clock.Advance(0.1);
            _transport.LocalInCover = false;
            _transport.Send(new SeatedPlayerState { State = new PlayerStateMessage(), InCover = true, Seat = 3 });
            StringAssert.EndsWith("3001", HexBytes.Hex(_socket.Sent[1].Payload), "siège jamais envoyé : rempli par le serveur");
        }

        [Test]
        public void RobotsLeaveChangedOnlyAndAllOncePerSecond()
        {
            var sent = new List<CompactRobotSnapshotMessage>();
            for (int step = 0; step < 25; step++) // 2,5 s à 10 Hz
            {
                _transport.Send(new RobotSnapshotMessage
                {
                    Tick = (uint)(3 * step),
                    Robots = new[]
                    {
                        new RobotPoseData { RobotId = 1, Position = new Vector3(0.1f * step, 0, 0) }, // avance de 10 cm par pas
                        new RobotPoseData { RobotId = 2, Position = new Vector3(5, 0, 5) },           // immobile
                        new RobotPoseData { RobotId = 3, Position = new Vector3(0.0002f * step, 0, 0) }, // moins d'un demi-centimètre en tout
                    },
                });
                sent.Add((CompactRobotSnapshotMessage)_socket.SentMessages().Last());
                _clock.Advance(0.1);
            }

            Assert.AreEqual(25, sent.Count);
            CollectionAssert.AreEqual(new[] { 0, 10, 20 }, Enumerable.Range(0, 25).Where(i => sent[i].Full));
            foreach (CompactRobotSnapshotMessage frame in sent)
            {
                uint[] ids = frame.Robots.Select(r => r.RobotId).ToArray();
                CollectionAssert.AreEqual(frame.Full ? new uint[] { 1, 2, 3 } : new uint[] { 1 }, ids, "tick " + frame.Tick);
            }
        }

        [Test]
        public void BecomingHostSendsAllRobots()
        {
            var robots = new[] { new RobotPoseData { RobotId = 7 } };
            _transport.Send(new RobotSnapshotMessage { Robots = robots });
            _clock.Advance(0.1);
            _transport.Send(new RobotSnapshotMessage { Robots = robots });
            Assert.IsEmpty(((CompactRobotSnapshotMessage)_socket.SentMessages().Last()).Robots);

            _socket.Receive(new HostMigrationMessage { NewHostUserId = "autre" });
            _socket.Receive(new HostMigrationMessage { NewHostUserId = "moi" });
            _clock.Advance(0.1);
            _transport.Send(new RobotSnapshotMessage { Robots = robots });
            var last = (CompactRobotSnapshotMessage)_socket.SentMessages().Last();
            Assert.IsTrue(last.Full);
            Assert.AreEqual(1, last.Robots.Count);
        }

        [Test]
        public void TargetUserBecomesItsSeat()
        {
            _transport.SeatOfUser = id => id == "autre" ? 2u : 0u;
            _transport.Send(new RobotSnapshotMessage
            {
                Robots = new[]
                {
                    new RobotPoseData { RobotId = 1, TargetUserId = "autre", AimProgress = 0.5f, Yaw = 1f },
                    new RobotPoseData { RobotId = 2, TargetUserId = "inconnu" },
                    new RobotPoseData { RobotId = 3 },
                },
            });

            var frame = (CompactRobotSnapshotMessage)_socket.SentMessages()[0];
            CollectionAssert.AreEqual(new uint[] { 2, 0, 0 }, frame.Robots.Select(r => r.TargetSeat));
            Assert.AreEqual(128f / 255, frame.Robots[0].AimProgress, 1e-6f);
            Assert.AreEqual(1f, frame.Robots[0].Yaw, 1e-4f);
        }

        [Test]
        public void SeatGivenWithTheSnapshotWinsOverTheLookup()
        {
            _transport.SeatOfUser = id => 4u;
            _transport.Send(new SeatedRobotSnapshot
            {
                Snapshot = new RobotSnapshotMessage { Robots = new[] { new RobotPoseData { RobotId = 1, TargetUserId = "autre" }, new RobotPoseData { RobotId = 2, TargetUserId = "autre" } } },
                TargetSeats = new uint[] { 3 },
            });

            var frame = (CompactRobotSnapshotMessage)_socket.SentMessages()[0];
            CollectionAssert.AreEqual(new uint[] { 3, 4 }, frame.Robots.Select(r => r.TargetSeat));
        }

        [Test]
        public void CompactSnapshotFromTheSimulationFollowsTheSameRule()
        {
            var robots = new[] { new CompactRobotPose { RobotId = 4 } };
            _transport.Send(new CompactRobotSnapshotMessage { Robots = robots });
            _clock.Advance(0.1);
            _transport.Send(new CompactRobotSnapshotMessage { Robots = robots, Full = true });
            var second = (CompactRobotSnapshotMessage)_socket.SentMessages()[1];
            Assert.IsFalse(second.Full, "c'est le transport qui décide des envois complets");
            Assert.IsEmpty(second.Robots);
        }
    }
}
