using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Adresse du socket, puis réception de <see cref="ProtobufMatchSocket"/> : données et présences du match rejoint, erreurs.</summary>
    public sealed partial class ProtobufMatchSocketTests
    {
        private BlockingCollection<MatchSocketData> _received;

        [Test]
        public void RealtimeUriIsTheProtobufSocket()
        {
            Assert.AreEqual("ws://127.0.0.1:7350/ws?format=protobuf&status=false", ProtobufMatchSocket.RealtimeUri(new Uri("http://127.0.0.1:7350")).AbsoluteUri);
            Assert.AreEqual("wss://jeu.example/ws?format=protobuf&status=false", ProtobufMatchSocket.RealtimeUri(new Uri("https://jeu.example/")).AbsoluteUri);
            Assert.Throws<ArgumentException>(() => ProtobufMatchSocket.RealtimeUri(new Uri("ftp://x")));
        }

        [Test]
        public void OnlyMatchDataOfTheJoinedMatchIsReceived()
        {
            Join();
            _server.SendAsync(Data("autre.u1", 17, new byte[] { 9 })).Wait();
            _server.SendAsync(Data(M, 17, Enumerable.Range(0, 300).Select(i => (byte)i).ToArray()), fragments: 3).Wait();
            _server.SendAsync(Data(M, 1, new byte[] { 1 }, sender: B)).Wait();

            Assert.IsTrue(_received.TryTake(out MatchSocketData first, 5000));
            Assert.AreEqual(17L, first.OpCode, "message d'un autre match ignoré");
            Assert.AreEqual(300, first.Payload.Length);
            Assert.AreEqual(255, first.Payload[255]);
            Assert.AreEqual(string.Empty, first.SenderUserId);
            Assert.IsTrue(_received.TryTake(out MatchSocketData second, 5000));
            Assert.AreEqual(B, second.SenderUserId);
        }

        [Test]
        public void PresenceEventsOfTheJoinedMatchAreRaised()
        {
            var events = new BlockingCollection<(IReadOnlyList<string>, IReadOnlyList<string>)>();
            _socket.PresenceChanged += (joins, leaves) => events.Add((joins, leaves));
            Join();
            _server.SendAsync(Envelope(string.Empty, 18, w =>
            {
                w.String(1, M);
                w.Message(2, B, (pw, id) => pw.String(1, id));
                w.Message(3, A, (pw, id) => pw.String(1, id));
            })).Wait();

            Assert.IsTrue(events.TryTake(out (IReadOnlyList<string> Joins, IReadOnlyList<string> Leaves) e, 5000));
            CollectionAssert.AreEqual(new[] { B }, e.Joins);
            CollectionAssert.AreEqual(new[] { A }, e.Leaves);
        }

        [Test]
        public void ErrorWithoutCidIsCountedWithoutClosing()
        {
            Join();
            _server.SendAsync(Envelope(string.Empty, 11, w => { w.Int(1, 3); w.String(2, "Invalid match ID"); })).Wait();
            Assert.That(() => _socket.ServerErrors, Is.EqualTo(1).After(5000, 20));
            Assert.AreEqual(3, _socket.LastServerErrorCode);
            Assert.IsTrue(_socket.IsConnected);
        }

        [Test]
        public void MalformedEnvelopesAreDroppedWithoutClosing()
        {
            Join();
            _server.SendAsync(new byte[] { 0x0a, 0x05, 0x31 }).Wait();
            _server.SendAsync(Data(M, 17, new byte[] { 2 })).Wait();
            Assert.IsTrue(_received.TryTake(out MatchSocketData data, 5000));
            CollectionAssert.AreEqual(new byte[] { 2 }, data.Payload);
            Assert.AreEqual(1, _socket.MalformedEnvelopes);
            Assert.IsTrue(_socket.IsConnected);
        }

        [Test]
        public void LeftMatchIsNoLongerDelivered()
        {
            Join();
            System.Threading.Tasks.Task leave = _socket.LeaveMatchAsync(M, CancellationToken.None);
            _server.SendAsync(Envelope(_server.ReceiveCidAsync().Result, 0, null)).Wait();
            Assert.IsTrue(leave.Wait(5000));

            _server.SendAsync(Data(M, 17, new byte[] { 1 })).Wait();
            Assert.IsFalse(_received.TryTake(out _, 200), "match quitté");
        }

        private static byte[] Data(string matchId, long opCode, byte[] data, string sender = null) => Envelope(string.Empty, 14, w =>
        {
            w.String(1, matchId);
            if (sender != null)
            {
                w.Message(2, sender, (pw, id) => pw.String(1, id));
            }

            w.Int(3, opCode);
            w.Bytes(4, data);
            w.Bool(5, true);
        });

        partial void OnSetUp()
        {
            _received = new BlockingCollection<MatchSocketData>();
            _socket.Received += _received.Add;
        }
    }
}
