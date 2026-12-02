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
    /// <summary>Formes envoyées des ADR 0008 et 0010 : pose compacte, robots par variations, envois complets, sièges.</summary>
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
        public void PoseCarriesCoverButNeverASeat()
        {
            _transport.Send(new PlayerStateMessage { InCover = true, Seat = 3 });
            _transport.Update();
            PlayerStateMessage state = _socket.SentFrames()[0].State;
            Assert.IsTrue(state.InCover);
            Assert.AreEqual(0u, state.Seat, "siège jamais envoyé : rempli par le serveur");
        }

        [Test]
        public void PitchAndYawSurviveTheCompactPose()
        {
            Quaternion rotation = Quaternion.CreateFromYawPitchRoll(2.5f, -0.4f, 0.3f);
            _transport.Send(new PlayerStateMessage { Rotation = rotation });
            _transport.Update();
            PlayerStateMessage state = _socket.SentFrames()[0].State;
            Assert.AreEqual(Compact.ToCentidegrees(2.5f), state.YawCdeg, 1);
            Assert.AreEqual(Compact.ToCentidegrees(-0.4f), state.PitchCdeg, 1);
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, Compact.Rotation(state.YawCdeg, state.PitchCdeg));
            Assert.Less(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, rotation), forward), 2e-4f, "même regard, roulis perdu");
        }

        [Test]
        public void RobotsLeaveAsVariationsAndAllEveryFiveSeconds()
        {
            var frames = new List<CompactRobotSnapshotMessage>();
            RobotPoseData[] Robots(int step) => new[]
            {
                new RobotPoseData { RobotId = 1, Position = new Vector3(0.1f * step, 0, 0), Yaw = 0.01f * step }, // avance de 10 cm par pas
                new RobotPoseData { RobotId = 2, Position = new Vector3(5, 0, 5) },                             // immobile
                new RobotPoseData { RobotId = 3, Position = new Vector3(0.00005f * step, 0, 0) },               // moins d'un demi-centimètre en tout
                new RobotPoseData { RobotId = 4, State = step < 30 ? RobotState.Advancing : RobotState.Aiming }, // change d'état une fois
            };
            for (int step = 0; step < 60; step++) // 6 s à 10 Hz
            {
                _transport.Send(new RobotSnapshotMessage { Tick = (uint)(3 * step), Robots = Robots(step) });
                _transport.Update();
                frames.Add(_socket.SentFrames().Last().Robots);
                _clock.Advance(0.1);
            }

            Assert.AreEqual(60, frames.Count);
            CollectionAssert.AreEqual(new[] { 0, 50 }, Enumerable.Range(0, 60).Where(i => frames[i].Full), "toutes les 5 s (ADR 0010)");
            foreach (CompactRobotSnapshotMessage frame in frames.Where(f => f.Full))
            {
                CollectionAssert.AreEqual(new uint[] { 1, 2, 3, 4 }, frame.Robots.Select(r => r.RobotId));
                Assert.IsEmpty(frame.Deltas, "une trame complète n'a que des poses absolues");
            }

            foreach (CompactRobotSnapshotMessage frame in frames.Where(f => !f.Full))
            {
                Assert.IsEmpty(frame.Robots);
                Assert.AreEqual(frame.Tick == 90 ? new uint[] { 1, 4 } : new uint[] { 1 }, frame.Deltas.Select(d => d.RobotId).ToArray(), "tick " + frame.Tick);
            }

            RobotDeltaData moving = frames[1].Deltas[0];
            Assert.AreEqual((10, 0, 0, 57), (moving.DxCm, moving.DyCm, moving.DzCm, moving.DyawCdeg));
            Assert.IsNull(moving.State, "inchangé : absent");
            Assert.AreEqual(RobotState.Aiming, frames[30].Deltas[1].State);

            // Reconstruction exacte depuis le dernier envoi complet.
            var robots = frames[50].Robots.ToDictionary(r => r.RobotId);
            foreach (RobotDeltaData d in frames.Skip(51).SelectMany(f => f.Deltas))
            {
                robots[d.RobotId] = Compact.Apply(robots[d.RobotId], d);
            }

            foreach (RobotPoseData truth in Robots(59))
            {
                CompactRobotPoseData expected = Compact.FromPose(truth, 0);
                CompactRobotPoseData rebuilt = robots[truth.RobotId];
                Assert.AreEqual((expected.XCm, expected.YCm, expected.ZCm, expected.YawCdeg, expected.State), (rebuilt.XCm, rebuilt.YCm, rebuilt.ZCm, rebuilt.YawCdeg, rebuilt.State));
            }
        }

        [Test]
        public void NewRobotLeavesAbsoluteAndYawVariationIsNotWrapped()
        {
            _transport.Send(new CompactRobotSnapshotMessage { Robots = new[] { new CompactRobotPoseData { RobotId = 1, YawCdeg = 17990 } } });
            _transport.Update();
            _clock.Advance(0.1);
            _transport.Send(new CompactRobotSnapshotMessage
            {
                Robots = new[] { new CompactRobotPoseData { RobotId = 1, YawCdeg = -17990 }, new CompactRobotPoseData { RobotId = 2, XCm = 7 } },
            });
            _transport.Update();
            CompactRobotSnapshotMessage frame = _socket.SentFrames()[1].Robots;
            Assert.IsFalse(frame.Full);
            Assert.AreEqual(-35980, frame.Deltas.Single().DyawCdeg, "différence exacte des entiers");
            Assert.AreEqual(7, frame.Robots.Single().XCm, "robot encore jamais envoyé : pose absolue");
        }

        [Test]
        public void BecomingHostOrReconnectingSendsAllRobots()
        {
            var robots = new[] { new RobotPoseData { RobotId = 7 } };
            void SendRobots()
            {
                _clock.Advance(0.1);
                _transport.Send(new RobotSnapshotMessage { Robots = robots });
                _transport.Update();
            }

            SendRobots();
            SendRobots();
            Assert.IsEmpty(_socket.SentFrames().Last().Robots.Robots);
            Assert.IsEmpty(_socket.SentFrames().Last().Robots.Deltas, "inchangé : rien");

            _socket.Receive(new HostMigrationMessage { NewHostUserId = "autre" });
            _socket.Receive(new HostMigrationMessage { NewHostUserId = "moi" });
            SendRobots();
            Assert.IsTrue(_socket.SentFrames().Last().Robots.Full, "prise d'hôte");

            SendRobots();
            _socket.Drop();
            _clock.Advance(1);
            _transport.Update();
            SendRobots();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
            Assert.IsTrue(_socket.SentFrames().Last().Robots.Full, "reprise : bases remises à zéro");
        }

        [Test]
        public void TargetUserBecomesItsSeatAndAGivenSeatWins()
        {
            _transport.SeatOfUser = id => id == "autre" ? 2u : 0u;
            _transport.Send(new RobotSnapshotMessage
            {
                Robots = new[]
                {
                    new RobotPoseData { RobotId = 1, TargetUserId = "autre", AimProgress = 0.5f, Yaw = 1f },
                    new RobotPoseData { RobotId = 2, TargetUserId = "inconnu" },
                    new RobotPoseData { RobotId = 3, TargetUserId = "autre", TargetSeat = 4 },
                },
            });
            _transport.Update();

            IReadOnlyList<CompactRobotPoseData> sent = _socket.SentFrames()[0].Robots.Robots;
            CollectionAssert.AreEqual(new uint[] { 2, 0, 4 }, sent.Select(r => r.TargetSeat));
            Assert.AreEqual(128u, sent[0].AimProgress);
            Assert.AreEqual(5730, sent[0].YawCdeg, "1 rad = 57,30°");
        }

        [Test]
        public void TheTransportDecidesFullFrames()
        {
            var robots = new[] { new CompactRobotPoseData { RobotId = 4 } };
            _transport.Send(new CompactRobotSnapshotMessage { Robots = robots });
            _transport.Update();
            _clock.Advance(0.1);
            _transport.Send(new CompactRobotSnapshotMessage { Robots = robots, Full = true });
            _transport.Update();
            CompactRobotSnapshotMessage second = _socket.SentFrames()[1].Robots;
            Assert.IsFalse(second.Full, "c'est le transport qui décide des envois complets");
            Assert.IsEmpty(second.Robots);
        }
    }
}
