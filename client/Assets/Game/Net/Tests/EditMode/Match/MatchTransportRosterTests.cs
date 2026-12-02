using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>ADR 0014 : le drapeau <c>connected</c> de chaque siège de <c>SquadRoster</c>, et son événement.</summary>
    public sealed class MatchTransportRosterTests
    {
        private const string Me = "11111111-1111-4111-8111-111111111111";
        private const string Other = "22222222-2222-4222-8222-222222222222";
        private const string Third = "33333333-3333-4333-8333-333333333333";

        private FakeMatchSocket _socket;
        private MatchTransport _transport;
        private List<(uint Seat, bool Connected)> _changes;

        [SetUp]
        public void SetUp()
        {
            _socket = new FakeMatchSocket(Me, Other);
            _transport = new MatchTransport(_socket, new ManualClock(10));
            _changes = new List<(uint, bool)>();
            _transport.SeatConnectionChanged += (seat, connected) => _changes.Add((seat, connected));
            _transport.JoinAsync("m1", CancellationToken.None).GetAwaiter().GetResult();
        }

        [Test]
        public void EachSeatCarriesItsConnectedFlag()
        {
            _socket.Receive(Roster((1, Me, true), (2, Other, false), (3, Third, true)));
            Assert.AreEqual((true, false, true, false), (_transport.IsSeatConnected(1), _transport.IsSeatConnected(2), _transport.IsSeatConnected(3), _transport.IsSeatConnected(4)));
            Assert.AreEqual(
                new[] { (1u, Me, true), (2u, Other, false), (3u, Third, true) },
                _transport.Seats.Select(s => (s.Seat, s.UserId, s.Connected)).ToArray(),
                "sièges dans l'ordre, avec leur joueur");
            Assert.IsFalse(_transport.IsSeatConnected(0));
        }

        [Test]
        public void ChangesAreRaisedByUpdateOnlyWhenAFlagChanges()
        {
            _socket.Receive(Roster((2, Other, true), (1, Me, true)));
            Assert.IsEmpty(_changes, "levé par Update, pas sur le thread du socket");
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (1u, true), (2u, true) }, _changes, "par siège croissant");

            _changes.Clear();
            _socket.Receive(Roster((1, Me, true), (2, Other, true)));
            _transport.Update();
            Assert.IsEmpty(_changes, "même roster : rien");

            _socket.Receive(Roster((1, Me, true), (2, Other, false), (3, Third, true)));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (2u, false), (3u, true) }, _changes, "place gardée, non connectée ; nouvel entrant");

            _changes.Clear();
            _socket.Receive(Roster((1, Me, true), (2, Other, true)));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (2u, true), (3u, false) }, _changes, "retour du joueur ; un siège qui quitte le roster n'est plus connecté");
            Assert.IsFalse(_transport.IsSeatConnected(3));
            Assert.AreEqual(string.Empty, _transport.UserOfSeat(3));
        }

        [Test]
        public void ANewMatchForgetsSeatsAndPendingChanges()
        {
            _socket.Receive(Roster((1, Me, true), (2, Other, true)));
            _transport.LeaveAsync(CancellationToken.None).GetAwaiter().GetResult();
            _transport.JoinAsync("m2", CancellationToken.None).GetAwaiter().GetResult();
            _transport.Update();
            Assert.IsEmpty(_changes, "changements d'un match quitté jetés");
            Assert.IsFalse(_transport.IsSeatConnected(1));
            Assert.IsEmpty(_transport.Seats);

            _socket.Receive(Roster((1, Me, true)));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (1u, true) }, _changes, "repart de « aucun siège connecté »");
        }

        private static SquadRosterMessage Roster(params (uint Seat, string User, bool Connected)[] seats) => new SquadRosterMessage
        {
            Seats = seats.Select(s => new SeatAssignmentData { Seat = s.Seat, UserId = s.User, Connected = s.Connected }).ToArray(),
            HostSeat = 1,
        };
    }
}
