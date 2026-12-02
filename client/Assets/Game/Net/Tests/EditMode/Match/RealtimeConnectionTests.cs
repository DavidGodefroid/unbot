using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>Connexion du socket temps réel contre un serveur factice en vraies trames WebSocket.</summary>
    [Timeout(20000)]
    public sealed class RealtimeConnectionTests
    {
        private LoopbackRealtimeServer _server;
        private RealtimeConnection _connection;
        private BlockingCollection<byte[]> _received;
        private int _closed;

        [SetUp]
        public void SetUp()
        {
            _closed = 0; // NUnit garde la même instance d'un test à l'autre
            _server = new LoopbackRealtimeServer();
            _connection = new RealtimeConnection(_server.Connect(CancellationToken.None).Result);
            _received = new BlockingCollection<byte[]>();
            _connection.MessageReceived += (buffer, count) => _received.Add(buffer.Take(count).ToArray());
            _connection.Closed += () => Interlocked.Increment(ref _closed);
            _connection.Start();
        }

        [TearDown]
        public void TearDown()
        {
            _connection.Dispose();
            _server.Dispose();
        }

        [Test]
        public void FragmentedMessagesAreReassembled()
        {
            byte[] big = Enumerable.Range(0, 10000).Select(i => (byte)(i * 7)).ToArray();
            _server.SendAsync(big, fragments: 9).Wait();
            _server.SendAsync(new byte[] { 1, 2 }, fragments: 2).Wait();

            Assert.IsTrue(_received.TryTake(out byte[] first, 5000));
            CollectionAssert.AreEqual(big, first, "plus grand que le tampon initial de 4 Kio");
            Assert.IsTrue(_received.TryTake(out byte[] second, 5000));
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, second);
            Assert.IsTrue(_connection.IsOpen);
        }

        [Test]
        public void ThrowingSubscriberIsCountedAndReadingGoesOn()
        {
            int calls = 0;
            _connection.MessageReceived += (buffer, count) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new InvalidOperationException("abonné fautif (test)");
                }
            };

            _server.SendAsync(new byte[] { 1 }).Wait();
            _server.SendAsync(new byte[] { 2 }).Wait();

            Assert.IsTrue(_received.TryTake(out _, 5000));
            Assert.IsTrue(_received.TryTake(out byte[] second, 5000), "la lecture continue");
            CollectionAssert.AreEqual(new byte[] { 2 }, second);
            Assert.That(() => _connection.HandlerErrors, Is.EqualTo(1).After(5000, 20));
            Assert.IsTrue(_connection.IsOpen);
        }

        [Test]
        public void ThrowingClosedSubscriberStillCompletesTheClose()
        {
            _connection.Closed += () => throw new InvalidOperationException("abonné fautif (test)");
            Assert.IsTrue(_connection.CloseAsync(CancellationToken.None).Wait(5000));
            Assert.AreEqual(1, Volatile.Read(ref _closed));
            Assert.AreEqual(1, _connection.HandlerErrors);
        }

        [Test]
        public void TextMessagesAreDroppedAndCounted()
        {
            _server.SendAsync(new byte[] { 0x7b, 0x7d }, type: WebSocketMessageType.Text).Wait();
            _server.SendAsync(new byte[] { 3 }).Wait();
            Assert.IsTrue(_received.TryTake(out byte[] only, 5000));
            CollectionAssert.AreEqual(new byte[] { 3 }, only);
            Assert.AreEqual(1, _connection.DroppedTextMessages);
        }

        [Test]
        public void OversizedMessageClosesTheConnection()
        {
            _server.SendAsync(new byte[RealtimeConnection.MaxMessageBytes + 1]).Wait();
            Assert.That(() => Volatile.Read(ref _closed), Is.EqualTo(1).After(5000, 20));
            Assert.IsEmpty(_received);
            Assert.IsFalse(_connection.IsOpen);
        }

        [Test]
        public void MessageOfExactlyTheLimitIsAccepted()
        {
            _server.SendAsync(new byte[RealtimeConnection.MaxMessageBytes], fragments: 3).Wait();
            Assert.IsTrue(_received.TryTake(out byte[] message, 5000));
            Assert.AreEqual(RealtimeConnection.MaxMessageBytes, message.Length);
            Assert.IsTrue(_connection.IsOpen);
        }

        [Test]
        public void SendsFromManyThreadsLeaveWholeAndInOrderPerThread()
        {
            const int threads = 4, each = 250;
            Parallel.For(0, threads, t =>
            {
                for (int i = 0; i < each; i++)
                {
                    _connection.Enqueue(new[] { (byte)t, (byte)i, (byte)(i >> 8) });
                }
            });

            var next = new int[threads];
            for (int n = 0; n < threads * each; n++)
            {
                byte[] message = _server.ReceiveAsync().Result;
                Assert.AreEqual(3, message.Length);
                Assert.AreEqual(next[message[0]]++, message[1] | (message[2] << 8), "ordre d'un même thread");
            }
        }

        [Test]
        public void ServerCloseRaisesClosedOnce()
        {
            _server.Server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "fin", CancellationToken.None).Wait();
            Assert.That(() => Volatile.Read(ref _closed), Is.EqualTo(1).After(5000, 20));
            _connection.Abort();
            _connection.CloseAsync(CancellationToken.None).Wait();
            Assert.AreEqual(1, Volatile.Read(ref _closed));
            _connection.Enqueue(new byte[] { 1 }); // sans effet, sans exception
        }

        [Test]
        public void LostConnectionRaisesClosed()
        {
            _server.Server.Abort();
            Assert.That(() => Volatile.Read(ref _closed), Is.EqualTo(1).After(5000, 20));
            Assert.IsFalse(_connection.IsOpen);
        }

        [Test]
        public void CloseWaitsForClosedEvenWhenTheReadLoopSeesTheCloseFirst()
        {
            var raised = new ManualResetEventSlim();
            _connection.Closed += () =>
            {
                Thread.Sleep(50);
                raised.Set();
            };
            Task echo = Task.Run(() => _server.Server.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None));
            _connection.CloseAsync(CancellationToken.None).Wait();
            Assert.IsTrue(raised.IsSet, "Closed levé avant la fin de CloseAsync");
            echo.Wait(5000);
        }

        [Test]
        public void CloseSendsACloseFrame()
        {
            _connection.CloseAsync(CancellationToken.None).Wait();
            Assert.IsNull(_server.ReceiveAsync().Result, "trame de fermeture reçue");
            Assert.AreEqual(1, Volatile.Read(ref _closed));
            Assert.IsFalse(_connection.IsOpen);
        }
    }
}
