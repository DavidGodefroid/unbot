using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Socket Protobuf (ADR 0010, point 1) contre un serveur factice en vraies trames WebSocket.
    /// Chaque attente est bornée et chaque test a un délai : un défaut qui ne répond jamais fait échouer
    /// le test au lieu de bloquer la suite.</summary>
    [Timeout(20000)]
    public sealed partial class ProtobufMatchSocketTests
    {
        private const string M = RealtimeVectors.MatchId;
        private const string A = RealtimeVectors.UserA;
        private const string B = RealtimeVectors.UserB;

        private LoopbackRealtimeServer _server;
        private ProtobufMatchSocket _socket;
        private int _closed;

        [SetUp]
        public void SetUp()
        {
            _closed = 0; // NUnit garde la même instance d'un test à l'autre
            _server = new LoopbackRealtimeServer();
            _socket = new ProtobufMatchSocket(_server.Connect) { ReplyTimeout = TimeSpan.FromSeconds(5) };
            OnSetUp();
            _socket.Closed += () => Interlocked.Increment(ref _closed);
        }

        [TearDown]
        public void TearDown()
        {
            _socket.Dispose();
            _server.Dispose();
        }

        [Test]
        public void JoinSendsMatchJoinAndReturnsSelfAndOthers()
        {
            MatchSocketJoin join = Join();
            Assert.AreEqual(A, join.LocalUserId);
            CollectionAssert.AreEqual(new[] { B }, join.PresentUserIds, "soi-même jamais dans les présents, doublons retirés");
            Assert.IsTrue(_socket.IsConnected);
        }

        [Test]
        public void RefusedJoinThrowsTheServerError()
        {
            _socket.ConnectAsync(CancellationToken.None).Wait();
            Task<MatchSocketJoin> join = _socket.JoinMatchAsync(M, CancellationToken.None);
            string cid = _server.ReceiveCidAsync().Result;
            _server.SendAsync(Envelope(cid, 11, w => { w.Int(1, 4); w.String(2, "Match not found"); })).Wait();

            var error = (RealtimeErrorException)Assert.Throws<AggregateException>(() => join.Wait(5000)).InnerException;
            Assert.AreEqual(4, error.Code);
            Assert.IsTrue(_socket.IsConnected, "un refus ne ferme pas la connexion");
        }

        [Test]
        public void SendWritesAnUnreliableMatchDataSend()
        {
            Join();
            _socket.Send(M, 20, new byte[] { 8, 1 });
            Assert.AreEqual(HexBytes.Hex(RealtimeEnvelope.MatchDataSend(M, 20, new byte[] { 8, 1 }, false)), HexBytes.Hex(_server.ReceiveAsync().Result));
        }

        [Test]
        public void FailedConnectionLeavesTheSocketDisconnected()
        {
            _server.Accepts = false;
            Assert.Throws<AggregateException>(() => _socket.ConnectAsync(CancellationToken.None).Wait());
            Assert.IsFalse(_socket.IsConnected);
            Assert.IsInstanceOf<IOException>(Assert.Throws<AggregateException>(() => _socket.JoinMatchAsync(M, CancellationToken.None).Wait()).InnerException);
            _server.Accepts = true;
            Assert.AreEqual(A, Join().LocalUserId);
        }

        [Test]
        public void LeaveWaitsForTheAcknowledgement()
        {
            Join();
            Task leave = _socket.LeaveMatchAsync(M, CancellationToken.None);
            string cid = _server.ReceiveCidAsync().Result;
            Assert.IsFalse(leave.IsCompleted);
            _server.SendAsync(Envelope(cid, 0, null)).Wait();
            Assert.IsTrue(leave.Wait(5000));
        }

        [Test]
        public void ServerCloseRaisesClosedOnceAndFailsThePendingRequest()
        {
            _socket.ConnectAsync(CancellationToken.None).Wait();
            Task<MatchSocketJoin> join = _socket.JoinMatchAsync(M, CancellationToken.None);
            _server.ReceiveAsync().Wait();
            _server.Server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "fin", CancellationToken.None).Wait();

            Assert.IsInstanceOf<IOException>(Assert.Throws<AggregateException>(() => join.Wait(5000)).InnerException);
            Assert.That(() => Volatile.Read(ref _closed), Is.EqualTo(1).After(5000, 20));
            Assert.IsFalse(_socket.IsConnected);
            _socket.Send(M, 1, new byte[] { 1 }); // sans effet, sans exception
            Assert.IsTrue(_socket.LeaveMatchAsync(M, CancellationToken.None).Wait(1000), "hors connexion : rien à quitter, rien à attendre");
        }

        [Test]
        public void ReconnectingOpensANewConnection()
        {
            Join();
            _server.Server.Abort();
            Assert.That(() => _socket.IsConnected, Is.False.After(5000, 20));

            MatchSocketJoin again = Join();
            Assert.AreEqual(2, _server.Connections);
            Assert.AreEqual(A, again.LocalUserId);
            Assert.AreEqual(1, Volatile.Read(ref _closed));
        }

        [Test]
        public void UnansweredRequestTimesOut()
        {
            _socket.ReplyTimeout = TimeSpan.FromMilliseconds(100);
            _socket.ConnectAsync(CancellationToken.None).Wait();
            // Wait borné : un délai jamais armé laisse Wait rendre faux sans exception, et le test échoue.
            Assert.IsInstanceOf<TimeoutException>(Assert.Throws<AggregateException>(() => _socket.JoinMatchAsync(M, CancellationToken.None).Wait(2000)).InnerException);

            using (var cancel = new CancellationTokenSource())
            {
                _socket.ReplyTimeout = TimeSpan.FromSeconds(5);
                Task<MatchSocketJoin> join = _socket.JoinMatchAsync(M, cancel.Token);
                cancel.Cancel();
                Assert.IsInstanceOf<TaskCanceledException>(Assert.Throws<AggregateException>(() => join.Wait(2000)).InnerException);
            }
        }

        [Test]
        public void CloseSendsACloseFrame()
        {
            Join();
            _socket.CloseAsync(CancellationToken.None).Wait();
            Assert.IsNull(_server.ReceiveAsync().Result, "trame de fermeture reçue");
            Assert.AreEqual(1, Volatile.Read(ref _closed));
            Assert.IsFalse(_socket.IsConnected);
        }

        private static byte[] Envelope(string cid, int field, Action<ProtoWriter> body)
        {
            var w = new ProtoWriter();
            w.String(1, cid);
            if (body != null)
            {
                w.Message(field, body, (inner, b) => b(inner));
            }

            return w.ToArray();
        }

        partial void OnSetUp();

        /// <param name="beforeReply">Enveloppes que le serveur envoie entre <c>match_join</c> et sa réponse,
        /// comme Nakama 3.42.0 (<c>SquadRoster</c>, <c>WaveState</c>).</param>
        private MatchSocketJoin Join(params byte[][] beforeReply)
        {
            _socket.ConnectAsync(CancellationToken.None).Wait();
            Task<MatchSocketJoin> join = _socket.JoinMatchAsync(M, CancellationToken.None);
            string cid = _server.ReceiveCidAsync().Result;
            foreach (byte[] early in beforeReply)
            {
                _server.SendAsync(early).Wait();
            }

            _server.SendAsync(Envelope(cid, 12, w =>
            {
                w.String(1, M);
                w.Bool(2, true);
                foreach (string id in new[] { B, A, B })
                {
                    w.Message(5, id, (pw, u) => pw.String(1, u));
                }

                w.Message(6, A, (pw, u) => pw.String(1, u));
            })).Wait();
            Assert.IsTrue(join.Wait(5000));
            return join.Result;
        }
    }
}
