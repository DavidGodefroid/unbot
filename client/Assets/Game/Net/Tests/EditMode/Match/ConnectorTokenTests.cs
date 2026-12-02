using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// <see cref="ProtobufMatchSocket.Connector(Uri, SessionTokenSource)"/> : chaque ouverture de la
    /// WebSocket, reprise comprise, présente un jeton à jour. Serveur HTTP local qui fait la vraie
    /// poignée de main WebSocket (RFC 6455) et refuse, comme Nakama, un jeton qu'il ne connaît pas (401).
    /// </summary>
    public sealed class ConnectorTokenTests
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        private HandshakeServer _server;
        private string _token;
        private int _issued;
        private SessionTokenSource _tokens;

        [SetUp]
        public void SetUp()
        {
            _server = new HandshakeServer();
            _issued = 0;
            _tokens = new SessionTokenSource(() => _token, _ =>
            {
                _token = SessionTokenSourceTests.Jwt(Now.AddSeconds(60), "s" + ++_issued);
                return Task.FromResult(RpcReply.Ok("{}"));
            }, () => Now);
        }

        [TearDown]
        public void TearDown() => _server.Dispose();

        [Test]
        public void AResumeAfterTheTokenExpiredPresentsARenewedToken()
        {
            _token = SessionTokenSourceTests.Jwt(Now.AddSeconds(-30), "perime"); // dernier RPC il y a 90 s
            string renewed = SessionTokenSourceTests.Jwt(Now.AddSeconds(60), "s1");
            _server.Accepted[renewed] = true;
            var socket = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(_server.Uri, _tokens));

            Assert.IsTrue(socket.ConnectAsync(CancellationToken.None).Wait(10000));
            Assert.IsTrue(socket.IsConnected);
            CollectionAssert.AreEqual(new[] { "Bearer " + renewed }, _server.Authorizations, "jamais le jeton expiré");
            socket.Dispose();
        }

        [Test]
        public void ARefusedOpeningRenewsTheSessionForTheNextAttempt()
        {
            string revoked = SessionTokenSourceTests.Jwt(Now.AddSeconds(60), "revoque"); // valide en apparence
            _token = revoked;
            string renewed = SessionTokenSourceTests.Jwt(Now.AddSeconds(60), "s1");
            _server.Accepted[renewed] = true;
            Func<CancellationToken, Task<WebSocket>> connect = ProtobufMatchSocket.Connector(_server.Uri, _tokens);

            var refused = Assert.Throws<AggregateException>(() => connect(CancellationToken.None).Wait(10000));
            Assert.IsInstanceOf<WebSocketException>(refused.InnerException);
            Assert.AreEqual(0, _issued);

            using (WebSocket opened = connect(CancellationToken.None).Result)
            {
                Assert.AreEqual(WebSocketState.Open, opened.State);
            }

            Assert.AreEqual(1, _issued, "une session renouvelée après le refus");
            CollectionAssert.AreEqual(new[] { "Bearer " + revoked, "Bearer " + renewed }, _server.Authorizations);
            Assert.Throws<ArgumentNullException>(() => ProtobufMatchSocket.Connector(_server.Uri, (SessionTokenSource)null));
        }

        /// <summary>Accepte la poignée de main WebSocket si le jeton est dans <see cref="Accepted"/>, sinon 401.</summary>
        private sealed class HandshakeServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly List<TcpClient> _clients = new List<TcpClient>();

            public HandshakeServer()
            {
                _listener.Start();
                Uri = new Uri("http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port);
                _ = Task.Run(AcceptLoop);
            }

            public Uri Uri { get; }

            public ConcurrentDictionary<string, bool> Accepted { get; } = new ConcurrentDictionary<string, bool>();

            public List<string> Authorizations { get; } = new List<string>();

            public void Dispose()
            {
                _listener.Stop();
                lock (_clients)
                {
                    _clients.ForEach(c => c.Dispose());
                }
            }

            private async Task AcceptLoop()
            {
                try
                {
                    while (true)
                    {
                        TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        lock (_clients)
                        {
                            _clients.Add(client);
                        }

                        await Answer(client.GetStream()).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is ObjectDisposedException || e is SocketException || e is IOException)
                {
                    // Serveur arrêté.
                }
            }

            private async Task Answer(NetworkStream stream)
            {
                var request = new StringBuilder();
                var buffer = new byte[1];
                while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await stream.ReadAsync(buffer, 0, 1).ConfigureAwait(false) == 0)
                    {
                        return;
                    }

                    request.Append((char)buffer[0]);
                }

                string authorization = null;
                string key = null;
                foreach (string line in request.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int colon = line.IndexOf(':');
                    string name = colon > 0 ? line.Substring(0, colon).Trim() : string.Empty;
                    string value = colon > 0 ? line.Substring(colon + 1).Trim() : string.Empty;
                    authorization = name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ? value : authorization;
                    key = name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase) ? value : key;
                }

                lock (Authorizations)
                {
                    Authorizations.Add(authorization);
                }

                bool ok = authorization != null && authorization.StartsWith("Bearer ", StringComparison.Ordinal) &&
                    Accepted.ContainsKey(authorization.Substring(7));
                string response = ok
                    ? "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + AcceptKey(key) + "\r\n\r\n"
                    : "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                byte[] bytes = Encoding.ASCII.GetBytes(response);
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }

            private static string AcceptKey(string key)
            {
                using (SHA1 sha1 = SHA1.Create())
                {
                    return Convert.ToBase64String(sha1.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                }
            }
        }
    }
}
