using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Messages qui précèdent la réponse à <c>match_join</c>. Ordre observé contre Nakama 3.42.0 et le
    /// module de l'ADR 0010 (5 fois sur 5) : <c>MatchData:19 MatchData:9 Match(cid) MatchPresenceEvent
    /// MatchData:17</c>. Rien de ce qui arrive avant la réponse ne doit être perdu ni écrasé ensuite.
    /// </summary>
    public sealed class MatchTransportEntryTests
    {
        private const string Me = "11111111-1111-4111-8111-111111111111";
        private const string Other = "22222222-2222-4222-8222-222222222222";

        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;
        private List<(string Host, bool Local)> _hosts;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(10);
            _socket = new FakeMatchSocket(Me, Other);
            _transport = new MatchTransport(_socket, _clock);
            _hosts = new List<(string, bool)>();
            _transport.HostChanged += (host, local) => _hosts.Add((host, local));
        }

        [Test]
        public void RosterAndWaveSentBeforeTheJoinReplyAreKept()
        {
            _socket.BeforeJoinReply.Add(Roster(host: 2));
            _socket.BeforeJoinReply.Add(new WaveStateMessage { Phase = MatchPhase.Encounter, Wave = 3 });
            Join(creator: false);
            _transport.Update();

            Assert.AreEqual(Other, _transport.HostUserId, "hôte donné par le SquadRoster d'entrée");
            Assert.IsFalse(_transport.IsLocalHost);
            CollectionAssert.AreEqual(new[] { (Other, false) }, _hosts);
            Assert.AreEqual((1u, Other), (_transport.LocalSeat, _transport.UserOfSeat(2)));
            CollectionAssert.AreEqual(new[] { MatchOpCode.SquadRoster, MatchOpCode.WaveState }, Received().Select(m => m.OpCode));
        }

        [Test]
        public void RosterNamingTheLocalPlayerMakesItHostOnceItsIdentityIsKnown()
        {
            _socket.BeforeJoinReply.Add(Roster(host: 1));
            Join(creator: false);
            Assert.IsEmpty(_hosts, "levé par Update seulement, jamais sur le thread du socket");
            _transport.Update();

            Assert.IsTrue(_transport.IsLocalHost);
            CollectionAssert.AreEqual(new[] { (Me, true) }, _hosts, "un seul changement, avec « local » juste");
        }

        [Test]
        public void CreatorDoesNotOverrideTheRosterHost()
        {
            _socket.BeforeJoinReply.Add(Roster(host: 2));
            Join(creator: true);
            _transport.Update();

            Assert.AreEqual(Other, _transport.HostUserId);
            CollectionAssert.AreEqual(new[] { (Other, false) }, _hosts);
        }

        [Test]
        public void CreatorWithoutRosterIsTheHost()
        {
            Join(creator: true);
            _transport.Update();
            Assert.IsTrue(_transport.IsLocalHost);
            CollectionAssert.AreEqual(new[] { (Me, true) }, _hosts);
        }

        [Test]
        public void FirstFrameBeforeTheJoinReplyIsABaseForTheNextVariations()
        {
            _socket.BeforeJoinReply.Add(Frame(full: true, new CompactRobotPoseData { RobotId = 4, XCm = 100 }));
            Join(creator: false);
            _socket.Receive(new ServerFrameMessage
            {
                Tick = 2, Robots = new CompactRobotSnapshotMessage { Deltas = new[] { new RobotDeltaData { RobotId = 4, DxCm = 5 } } },
            });

            Assert.AreEqual(0, _transport.UnresolvedDeltas, "la base reçue avant la réponse n'est pas effacée");
            Assert.AreEqual(105, Received().OfType<ServerFrameMessage>().Last().Robots.Robots.Single().XCm);
        }

        [Test]
        public void HostIsKnownAgainAfterAResumeWhoseRosterPrecedesTheJoinReply()
        {
            _socket.BeforeJoinReply.Add(Roster(host: 1));
            Join(creator: false);
            _transport.Update();
            _socket.Drop();
            _clock.Advance(1);
            _transport.Update();

            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
            Assert.AreEqual(Me, _transport.HostUserId, "le SquadRoster de la reprise n'est pas écrasé");
            Assert.IsTrue(_transport.IsLocalHost);
            CollectionAssert.AreEqual(new[] { (Me, true), (string.Empty, false), (Me, true) }, _hosts);
        }

        [Test]
        public void ResumeFrameBeforeTheJoinReplyIsKeptAndOldBasesAreGone()
        {
            Join(creator: false);
            _socket.Receive(Frame(full: true, new CompactRobotPoseData { RobotId = 4, XCm = 100 }));
            _socket.Drop();
            _socket.BeforeJoinReply.Add(new ServerFrameMessage
            {
                Tick = 9, Robots = new CompactRobotSnapshotMessage { Deltas = new[] { new RobotDeltaData { RobotId = 4, DxCm = 5 } } },
            });
            _clock.Advance(1);
            _transport.Update();

            Assert.AreEqual(1, _transport.UnresolvedDeltas, "une nouvelle connexion repart sans base (ADR 0010, point 6)");
        }

        private static SquadRosterMessage Roster(uint host) => new SquadRosterMessage
        {
            Seats = new[] { new SeatAssignmentData { Seat = 1, UserId = Me, Connected = true }, new SeatAssignmentData { Seat = 2, UserId = Other, Connected = true } },
            HostSeat = host,
        };

        private static ServerFrameMessage Frame(bool full, params CompactRobotPoseData[] robots) => new ServerFrameMessage
        {
            Tick = 1, Robots = new CompactRobotSnapshotMessage { Full = full, Robots = robots },
        };

        private void Join(bool creator) => _transport.JoinAsync("m1", creator, CancellationToken.None).GetAwaiter().GetResult();

        private List<IMatchMessage> Received()
        {
            var received = new List<IMatchMessage>();
            while (_transport.TryReceive(out ReceivedMatchMessage m))
            {
                received.Add(m.Message);
            }

            return received;
        }
    }
}
