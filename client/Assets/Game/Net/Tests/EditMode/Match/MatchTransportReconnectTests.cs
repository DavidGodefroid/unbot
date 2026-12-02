using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Reprise en moins de 30 s, retour solo au-delà, migration d'hôte.</summary>
    public sealed class MatchTransportReconnectTests
    {
        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;
        private List<MatchEndReason> _ended;
        private int _reconnected;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(50);
            _socket = new FakeMatchSocket("moi", "autre");
            _transport = new MatchTransport(_socket, _clock);
            _ended = new List<MatchEndReason>();
            _reconnected = 0;
            _transport.MatchEnded += _ended.Add;
            _transport.Reconnected += () => _reconnected++;
        }

        [Test]
        public void ShortDropRejoinsTheSameMatch()
        {
            Join(false);
            _socket.Drop();
            Assert.AreEqual(MatchConnectionState.Reconnecting, _transport.State);
            Assert.AreEqual(50, _transport.DisconnectedSince);

            _transport.Send(new ShotClaimMessage());
            Assert.IsEmpty(_socket.Sent, "rien ne part pendant la coupure");

            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
            CollectionAssert.AreEqual(new[] { "m1", "m1" }, _socket.Joins);
            Assert.AreEqual(1, _reconnected);
            Assert.IsEmpty(_ended);
            Assert.AreEqual("moi", _transport.LocalUserId);
        }

        [Test]
        public void RetriesWithBackoffUntilTheSeatIsLostThenReturnsToSolo()
        {
            Join(false);
            _socket.CanConnect = false;
            _socket.Drop();
            var attempts = new List<double>();
            for (int frame = 0; frame < 40 * 30; frame++)
            {
                int before = _socket.Connects;
                _transport.Update();
                if (_socket.Connects > before)
                {
                    attempts.Add(_clock.ElapsedSeconds - 50);
                }

                _clock.Advance(1.0 / 30);
            }

            // 1, 2, puis 4 s entre deux essais, à une image près (30 images par seconde).
            double[] gaps = { 1, 2, 4, 4, 4, 4, 4, 4 };
            Assert.AreEqual(0, attempts[0], 1e-9, "premier essai tout de suite");
            Assert.AreEqual(gaps.Length + 1, attempts.Count);
            for (int i = 0; i < gaps.Length; i++)
            {
                Assert.AreEqual(gaps[i], attempts[i + 1] - attempts[i], 0.04, "essai " + (i + 1));
            }

            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            CollectionAssert.AreEqual(new[] { MatchEndReason.ReconnectionTimedOut }, _ended);
            Assert.AreEqual(string.Empty, _transport.LocalUserId);
            Assert.IsEmpty(_transport.MemberUserIds);
        }

        [Test]
        public void NetworkBackAfterTwentySecondsStillKeepsTheSeat()
        {
            Join(false);
            _socket.CanConnect = false;
            _socket.Drop();
            for (int second = 0; second < 30; second++)
            {
                _socket.CanConnect = second >= 20;
                _transport.Update();
                _clock.Advance(1);
            }

            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
            Assert.IsEmpty(_ended);
        }

        [Test]
        public void RefusedRejoinIsRetriedLikeANetworkError()
        {
            Join(false);
            _socket.CanJoin = false;
            _socket.Drop();
            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Reconnecting, _transport.State);
            _socket.CanJoin = true;
            _clock.Advance(1);
            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
        }

        [Test]
        public void LeavingDuringAnAttemptIgnoresItsLateSuccess()
        {
            Join(false);
            _socket.Drop();
            _socket.HeldJoin = new TaskCompletionSource<bool>();
            _transport.Update();
            _transport.LeaveAsync(CancellationToken.None).GetAwaiter().GetResult();

            _socket.HeldJoin.SetResult(true);
            SpinWait.SpinUntil(() => _socket.Leaves.Count == 2, 1000);
            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            Assert.AreEqual(0, _reconnected);
            Assert.IsEmpty(_ended, "le joueur est parti de lui-même");
            CollectionAssert.AreEqual(new[] { "m1", "m1" }, _socket.Leaves, "l'entrée réussie trop tard est quittée : pas de joueur fantôme");
        }

        [Test]
        public void AttemptThatSucceedsAfterTheSeatIsLostLeavesTheMatch()
        {
            Join(false);
            _socket.Drop();
            _socket.HeldJoin = new TaskCompletionSource<bool>();
            _transport.Update();
            _clock.Advance(MatchProtocol.SeatHoldSeconds);
            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            CollectionAssert.AreEqual(new[] { MatchEndReason.ReconnectionTimedOut }, _ended);

            _socket.HeldJoin.SetResult(true);
            SpinWait.SpinUntil(() => _socket.Leaves.Count == 1, 1000);
            CollectionAssert.AreEqual(new[] { "m1" }, _socket.Leaves, "le socket ne reste pas inscrit au match");
            Assert.AreEqual(MatchConnectionState.Disconnected, _transport.State);
            Assert.AreEqual(0, _reconnected);
        }

        [Test]
        public void DropDuringAnAttemptMakesItFail()
        {
            Join(false);
            _socket.Drop();
            _socket.HeldJoin = new TaskCompletionSource<bool>();
            _transport.Update();
            _socket.Drop(); // le socket rouvert meurt avant la fin de l'entrée
            _socket.HeldJoin.SetResult(true);
            Assert.AreEqual(MatchConnectionState.Reconnecting, _transport.State, "pas de Connected sur un socket mort");

            _socket.HeldJoin = null;
            _clock.Advance(1);
            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State, "l'essai suivant réussit");
        }

        [Test]
        public void DropDuringTheFirstJoinStartsTheReconnection()
        {
            _socket.HeldJoin = new TaskCompletionSource<bool>();
            Task join = _transport.JoinAsync("m1", CancellationToken.None);
            _socket.Drop();
            _socket.HeldJoin.SetResult(true);
            join.GetAwaiter().GetResult();
            Assert.AreEqual(MatchConnectionState.Reconnecting, _transport.State);

            _socket.HeldJoin = null;
            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
        }

        [Test]
        public void HostIsUnknownAfterTheReconnectionOfAMember()
        {
            Join(false);
            _socket.Receive(new HostMigrationMessage { NewHostUserId = "autre" });
            _transport.Update();
            var changes = new List<(string, bool)>();
            _transport.HostChanged += (host, local) => changes.Add((host, local));
            _socket.Drop();
            _transport.Update();

            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
            Assert.AreEqual(string.Empty, _transport.HostUserId, "l'hôte a pu changer pendant la coupure sans qu'on le sache");
            CollectionAssert.AreEqual(new[] { (string.Empty, false) }, changes);
        }

        [Test]
        public void OneAttemptAtATime()
        {
            Join(false);
            _socket.Drop();
            _socket.HeldJoin = new TaskCompletionSource<bool>();
            for (int i = 0; i < 10; i++)
            {
                _transport.Update();
                _clock.Advance(1);
            }

            Assert.AreEqual(2, _socket.Joins.Count, "l'entrée initiale, puis un seul essai en cours");
            _socket.HeldJoin.SetResult(true);
            SpinWait.SpinUntil(() => _transport.State == MatchConnectionState.Connected, 1000);
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);
        }

        [Test]
        public void FormerHostDoesNotAssumeItIsStillHost()
        {
            Join(true);
            _transport.Update();
            var changes = new List<(string, bool)>();
            _transport.HostChanged += (host, local) => changes.Add((host, local));
            _socket.Drop();
            _transport.Update();

            Assert.AreEqual(string.Empty, _transport.HostUserId);
            Assert.IsFalse(_transport.IsLocalHost);
            CollectionAssert.AreEqual(new[] { (string.Empty, false) }, changes);

            _socket.Receive(new HostMigrationMessage { NewHostUserId = "moi" });
            Assert.IsTrue(_transport.IsLocalHost, "le serveur le redésigne explicitement");
        }

        [Test]
        public void ShotNumbersRestartAtOneOnEachConnection()
        {
            Join(false);
            _transport.Send(new ShotClaimMessage { ShotSeq = 40 });
            _transport.Send(new ShotClaimMessage { ShotSeq = 41 });
            _socket.Drop();
            _transport.Update();
            _transport.Send(new ShotClaimMessage { ShotSeq = 42 });

            CollectionAssert.AreEqual(new uint[] { 1, 2, 1 }, _socket.SentMessages().Cast<ShotClaimMessage>().Select(s => s.ShotSeq));
        }

        private void Join(bool creator) => _transport.JoinAsync("m1", creator, CancellationToken.None).GetAwaiter().GetResult();
    }
}
