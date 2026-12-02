using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>ADR 0014 et 0015 : le drapeau <c>connected</c> et le pseudonyme de chaque siège de <c>SquadRoster</c>, et leurs événements.</summary>
    public sealed class MatchTransportRosterTests
    {
        private const string Me = "11111111-1111-4111-8111-111111111111";
        private const string Other = "22222222-2222-4222-8222-222222222222";
        private const string Third = "33333333-3333-4333-8333-333333333333";

        private FakeMatchSocket _socket;
        private MatchTransport _transport;
        private List<(uint Seat, bool Connected)> _changes;
        private List<(uint Seat, string Name)> _names;
        private List<string> _order;

        [SetUp]
        public void SetUp()
        {
            _socket = new FakeMatchSocket(Me, Other);
            _transport = new MatchTransport(_socket, new ManualClock(10));
            _changes = new List<(uint, bool)>();
            _names = new List<(uint, string)>();
            _order = new List<string>();
            _transport.SeatConnectionChanged += (seat, connected) =>
            {
                _changes.Add((seat, connected));
                _order.Add("connexion");
            };
            _transport.SeatDisplayNameChanged += (seat, name) =>
            {
                _names.Add((seat, name));
                _order.Add("pseudonyme");
            };
            _transport.JoinAsync("m1", CancellationToken.None).GetAwaiter().GetResult();
        }

        [Test]
        public void EachSeatCarriesItsConnectedFlag()
        {
            _socket.Receive(Roster((1, Me, true), (2, Other, false), (3, Third, true)));
            Assert.AreEqual((true, false, true, false), (_transport.IsSeatConnected(1), _transport.IsSeatConnected(2), _transport.IsSeatConnected(3), _transport.IsSeatConnected(4)));
            Assert.AreEqual((Me, Other, Third), (_transport.UserOfSeat(1), _transport.UserOfSeat(2), _transport.UserOfSeat(3)));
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
            Assert.AreEqual(string.Empty, _transport.UserOfSeat(1));

            _socket.Receive(Roster((1, Me, true)));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (1u, true) }, _changes, "repart de « aucun siège connecté »");
        }

        [Test]
        public void EachSeatCarriesItsDisplayName()
        {
            _socket.Receive(Named((1, Me, "Zoé_42"), (2, Other, string.Empty)));
            Assert.AreEqual(("Zoé_42", string.Empty, string.Empty), (_transport.DisplayNameOfSeat(1), _transport.DisplayNameOfSeat(2), _transport.DisplayNameOfSeat(3)));
            Assert.AreEqual(string.Empty, _transport.DisplayNameOfSeat(0));
        }

        [Test]
        public void NameChangesAreRaisedByUpdateOnlyWhenANameChanges()
        {
            _socket.Receive(Named((2, Other, "Bob"), (1, Me, "Zoé")));
            Assert.IsEmpty(_names, "levé par Update, pas sur le thread du socket");
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (1u, "Zoé"), (2u, "Bob") }, _names, "par siège croissant");
            CollectionAssert.AreEqual(new[] { "connexion", "connexion", "pseudonyme", "pseudonyme" }, _order, "connexions d'abord");

            _names.Clear();
            _socket.Receive(Named((1, Me, "Zoé"), (2, Other, "Bob")));
            _transport.Update();
            Assert.IsEmpty(_names, "mêmes pseudonymes : rien");

            _socket.Receive(Named((1, Me, "Zoé"), (2, Other, "Robert"), (3, Third, string.Empty)));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (2u, "Robert") }, _names, "pseudonyme changé ; un entrant sans pseudonyme ne change rien");

            _names.Clear();
            _socket.Receive(Named((1, Me, string.Empty), (3, Third, "Cléo")));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (1u, string.Empty), (2u, string.Empty), (3u, "Cléo") }, _names, "pseudonyme retiré ; siège parti ; pseudonyme ajouté");
            Assert.AreEqual(string.Empty, _transport.DisplayNameOfSeat(2));
        }

        [Test]
        public void ANewMatchForgetsNamesAndPendingNameChanges()
        {
            _socket.Receive(Named((1, Me, "Zoé")));
            _transport.LeaveAsync(CancellationToken.None).GetAwaiter().GetResult();
            _transport.JoinAsync("m2", CancellationToken.None).GetAwaiter().GetResult();
            _transport.Update();
            Assert.IsEmpty(_names, "changements d'un match quitté jetés");
            Assert.AreEqual(string.Empty, _transport.DisplayNameOfSeat(1));

            _socket.Receive(Named((1, Me, "Zoé")));
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (1u, "Zoé") }, _names, "repart de « aucun pseudonyme »");
        }

        private static SquadRosterMessage Named(params (uint Seat, string User, string Name)[] seats) => new SquadRosterMessage
        {
            Seats = seats.Select(s => new SeatAssignmentData { Seat = s.Seat, UserId = s.User, Connected = true, DisplayName = s.Name }).ToArray(),
            HostSeat = 1,
        };

        private static SquadRosterMessage Roster(params (uint Seat, string User, bool Connected)[] seats) => new SquadRosterMessage
        {
            Seats = seats.Select(s => new SeatAssignmentData { Seat = s.Seat, UserId = s.User, Connected = s.Connected }).ToArray(),
            HostSeat = 1,
        };
    }
}
