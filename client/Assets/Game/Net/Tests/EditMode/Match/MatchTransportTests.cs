using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    public sealed class MatchTransportTests
    {
        private const double SimStep = 1.0 / 30;

        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(100);
            _socket = new FakeMatchSocket("moi", "hôte", "autre");
            _transport = new MatchTransport(_socket, _clock);
        }

        [Test]
        public void JoinFillsIdentityAndMembers()
        {
            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            Join();

            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
            Assert.AreEqual("moi", _transport.LocalUserId);
            CollectionAssert.AreEquivalent(new[] { "moi", "hôte", "autre" }, _transport.MemberUserIds);
            CollectionAssert.AreEqual(new[] { "m1" }, _socket.Joins);
            Assert.AreEqual(string.Empty, _transport.HostUserId, "sans SquadRoster, hôte inconnu");
            Assert.IsFalse(_transport.IsLocalHost);
        }

        [Test]
        public void CreatorIsTheInitialHost()
        {
            _transport.JoinAsync("m1", true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.AreEqual("moi", _transport.HostUserId);
            Assert.IsTrue(_transport.IsLocalHost);
        }

        [Test]
        public void FailedJoinLeavesTheTransportDisconnected()
        {
            _socket.CanJoin = false;
            Assert.Throws<InvalidOperationException>(() => Join());
            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            Assert.AreEqual(string.Empty, _transport.LocalUserId);

            _socket.CanJoin = true;
            Join();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State, "on peut réessayer");
            Assert.Throws<InvalidOperationException>(() => Join(), "un seul match à la fois");
        }

        [Test]
        public void NothingIsSentOutsideAMatch()
        {
            _transport.Send(new ShotClaimMessage());
            _transport.Send(new PlayerStateMessage());
            _transport.Update();
            Assert.IsEmpty(_socket.Sent);
        }

        [Test]
        public void EventsLeaveImmediatelyInOrder()
        {
            Join();
            _transport.Send(new ShotClaimMessage { ShotSeq = 1 });
            _transport.Send(new DamageReportMessage { ShotSeq = 2 });
            _transport.Send(new ShotClaimMessage { ShotSeq = 3 });

            CollectionAssert.AreEqual(new long[] { 5, 4, 5 }, _socket.Sent.Select(s => s.OpCode));
            Assert.AreEqual(2u, ((ShotClaimMessage)_socket.SentMessages()[2]).ShotSeq, "shot_seq renuméroté par connexion (ADR 0008)");
        }

        [Test]
        public void PlayerStateLeavesAtTenHertzWhateverTheSimulationRate()
        {
            Join();
            for (int step = 0; step < 300; step++) // 10 s à 30 Hz
            {
                _transport.Send(new PlayerStateMessage { Tick = (uint)step });
                _transport.Update();
                _clock.Advance(SimStep);
            }

            var sent = _socket.SentFrames().Select(f => f.State).ToList();
            Assert.AreEqual(100, sent.Count);
            CollectionAssert.AreEqual(Enumerable.Repeat(20L, 100), _socket.Sent.Select(s => s.OpCode), "une ClientFrame par envoi (ADR 0010)");
            // Chaque envoi porte l'état le plus récent du moment : un tous les trois pas.
            CollectionAssert.AreEqual(Enumerable.Range(0, 100).Select(i => (uint)(3 * i)), sent.Select(s => s.Tick));
        }

        [TestCase(7, 70)]
        [TestCase(13, 100)]
        [TestCase(25, 100)]
        [TestCase(45, 100)]
        [TestCase(60, 100)]
        public void PlayerStateKeepsTenHertzOnAverageWhateverTheFrameRate(int framesPerSecond, int expected)
        {
            // Un état par image, Update à chaque image : au plus un envoi par image, 10 par seconde en
            // moyenne quand l'image est plus rapide (pas de dérive vers 9 Hz par arrondi à l'image).
            Join();
            var sentAt = new List<double>();
            for (int frame = 0; frame < 10 * framesPerSecond; frame++)
            {
                int before = _socket.Sent.Count;
                _transport.Send(new PlayerStateMessage { Tick = (uint)frame });
                _transport.Update();
                Assert.LessOrEqual(_socket.Sent.Count - before, 1, "jamais deux envois dans une image");
                if (_socket.Sent.Count > before)
                {
                    sentAt.Add(_clock.ElapsedSeconds);
                }

                _clock.Advance(1.0 / framesPerSecond);
            }

            Assert.AreEqual(expected, sentAt.Count, 1);
            for (int i = 1; i < sentAt.Count; i++)
            {
                Assert.GreaterOrEqual(sentAt[i] - sentAt[i - 1], Math.Min(0.1, 1.0 / framesPerSecond) - 1e-6, "pas de rafale de rattrapage");
            }
        }

        [Test]
        public void HeldStateLeavesOnUpdateWhenItsTurnComes()
        {
            Join();
            _transport.Send(new PlayerStateMessage { Tick = 1 });
            _transport.Send(new PlayerStateMessage { Tick = 2 });
            Assert.IsEmpty(_socket.Sent, "rien ne part avant Update");
            _transport.Update();
            Assert.AreEqual(1, _socket.Sent.Count);

            _clock.Advance(0.05);
            _transport.Send(new PlayerStateMessage { Tick = 3 });
            _transport.Update();
            Assert.AreEqual(1, _socket.Sent.Count, "pas avant 100 ms");

            _clock.Advance(0.05);
            _transport.Update();
            Assert.AreEqual(new uint[] { 2, 3 }, _socket.SentFrames().Select(f => f.State.Tick).ToArray());

            _clock.Advance(1);
            _transport.Update();
            Assert.AreEqual(2, _socket.Sent.Count, "rien à renvoyer");
        }

        [Test]
        public void PoseAndRobotsOfAStepLeaveTogetherWhateverTheOrder()
        {
            Join();
            _transport.Send(new RobotSnapshotMessage { Tick = 1 });
            _transport.Send(new PlayerStateMessage { Tick = 1 });
            Assert.IsEmpty(_socket.Sent, "rien ne part avant la fin du pas");
            _transport.Update();
            ClientFrameMessage first = _socket.SentFrames().Single();
            Assert.AreEqual((1u, 1u), (first.State.Tick, first.Robots.Tick));

            _clock.Advance(0.1);
            _transport.Send(new PlayerStateMessage { Tick = 2 }); // pose d'abord : même trame quand même
            _transport.Send(new RobotSnapshotMessage { Tick = 2 });
            _transport.Update();
            ClientFrameMessage second = _socket.SentFrames()[1];
            Assert.AreEqual((2u, 2u), (second.State.Tick, second.Robots.Tick));

            _clock.Advance(0.1);
            _transport.Send(new RobotSnapshotMessage { Tick = 3 });
            _transport.Update();
            ClientFrameMessage third = _socket.SentFrames()[2];
            Assert.IsNull(third.State, "robots seuls");
            Assert.AreEqual(3u, third.Robots.Tick);
        }

        [Test]
        public void ReceivedMessagesKeepOrderAndSender()
        {
            Join();
            _socket.Receive(new RobotDamagedMessage { RobotId = 4 });
            _socket.Receive(new ColocSampleMessage { FromUserId = "hôte" }, "hôte");

            Assert.IsTrue(_transport.TryReceive(out ReceivedMatchMessage first));
            Assert.AreEqual(4u, ((RobotDamagedMessage)first.Message).RobotId);
            Assert.AreEqual(string.Empty, first.SenderUserId);
            Assert.IsTrue(_transport.TryReceive(out ReceivedMatchMessage second));
            Assert.AreEqual("hôte", second.SenderUserId);
            Assert.IsFalse(_transport.TryReceive(out _));
        }

        [Test]
        public void UnknownOrMalformedMessagesAreDroppedWithoutException()
        {
            Join();
            _socket.Receive(99, new byte[] { 8, 1 });
            _socket.Receive(1, new byte[] { 0x0a });
            _socket.Receive(6, null);
            _socket.Receive(new KillConfirmedMessage { RobotId = 2 });

            Assert.AreEqual(3, _transport.RejectedMessages);
            Assert.IsTrue(_transport.TryReceive(out ReceivedMatchMessage only));
            Assert.IsInstanceOf<KillConfirmedMessage>(only.Message);
            Assert.IsFalse(_transport.TryReceive(out _));
        }

        [Test]
        public void HostMigrationChangesTheHostAndIsStillDelivered()
        {
            Join();
            var changes = new System.Collections.Generic.List<(string, bool)>();
            _transport.HostChanged += (host, local) => changes.Add((host, local));

            _socket.Receive(new HostMigrationMessage { NewHostUserId = "moi" });
            _socket.Receive(new HostMigrationMessage { NewHostUserId = "moi" });
            _socket.Receive(new HostMigrationMessage { NewHostUserId = "autre" });
            _transport.Update();

            CollectionAssert.AreEqual(new[] { ("moi", true), ("autre", false) }, changes);
            Assert.AreEqual("autre", _transport.HostUserId);
            Assert.IsTrue(_transport.TryReceive(out ReceivedMatchMessage m));
            Assert.IsInstanceOf<HostMigrationMessage>(m.Message);
        }

        [Test]
        public void PresencesUpdateMembersButNeverRemoveTheLocalPlayer()
        {
            Join();
            _socket.Presence(new[] { "nouveau" }, new[] { "autre", "moi" });
            CollectionAssert.AreEquivalent(new[] { "moi", "hôte", "nouveau" }, _transport.MemberUserIds);
        }

        [Test]
        public void LeaveClearsEverythingAndTellsTheServer()
        {
            Join();
            _transport.LeaveAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            CollectionAssert.AreEqual(new[] { "m1" }, _socket.Leaves);
            Assert.IsEmpty(_transport.MemberUserIds);
            _transport.Send(new ShotClaimMessage());
            Assert.IsEmpty(_socket.Sent);
        }

        [Test]
        public void LostConnectionStopsSending()
        {
            Join();
            _socket.Drop();
            Assert.AreNotEqual(MatchConnectionState.Connected, _transport.State);
            _transport.Send(new ShotClaimMessage());
            Assert.IsEmpty(_socket.Sent);
        }

        [Test]
        public void MessagesFromManyThreadsAreAllQueued()
        {
            Join();
            Parallel.For(0, 4000, i => _socket.Receive(new PickupGrantedMessage { PickupId = (uint)i }));
            int count = 0;
            while (_transport.TryReceive(out _))
            {
                count++;
            }

            Assert.AreEqual(4000, count);
        }

        [Test]
        public void SentPoseIsTheOneGiven()
        {
            Join();
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f);
            _transport.Send(new PlayerStateMessage { Position = new Vector3(1, 2, 3), Rotation = rotation, Weapon = WeaponId.SniperRifle });
            _transport.Update();
            PlayerStateMessage sent = _socket.SentFrames()[0].State;
            Assert.AreEqual((100, 200, 300), (sent.PositionCm.XCm, sent.PositionCm.YCm, sent.PositionCm.ZCm), "pose compacte (ADR 0010)");
            Assert.AreEqual(5730, sent.YawCdeg);
            Assert.AreEqual(0, sent.PitchCdeg);
            Assert.AreEqual(Vector3.Zero, sent.Position, "position flottante laissée vide");
            Assert.AreEqual(WeaponId.SniperRifle, sent.Weapon);
        }

        private void Join() => _transport.JoinAsync("m1", CancellationToken.None).GetAwaiter().GetResult();
    }
}
