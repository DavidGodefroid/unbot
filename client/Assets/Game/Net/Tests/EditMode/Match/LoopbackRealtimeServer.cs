using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Match;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Serveur temps réel factice sur une vraie connexion TCP locale, en trames WebSocket réelles
    /// (<see cref="WebSocket.CreateFromStream(Stream, bool, string, TimeSpan)"/>, sans poignée de
    /// main HTTP) : chaque <see cref="Connect"/> ouvre une connexion dont le test joue le côté serveur.
    /// </summary>
    internal sealed class LoopbackRealtimeServer : IDisposable
    {
        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly List<IDisposable> _owned = new List<IDisposable>();

        public LoopbackRealtimeServer()
        {
            _listener.Start();
        }

        /// <summary>Côté serveur de la dernière connexion ouverte.</summary>
        public WebSocket Server { get; private set; }

        public int Connections { get; private set; }

        /// <summary>Faux : la prochaine connexion échoue.</summary>
        public bool Accepts { get; set; } = true;

        public async Task<WebSocket> Connect(CancellationToken cancellationToken)
        {
            if (!Accepts)
            {
                throw new WebSocketException("connexion refusée (test)");
            }

            var client = new TcpClient();
            Task<TcpClient> accept = _listener.AcceptTcpClientAsync();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port).ConfigureAwait(false);
            TcpClient server = await accept.ConfigureAwait(false);
            _owned.Add(client);
            _owned.Add(server);
            Server = WebSocket.CreateFromStream(server.GetStream(), true, null, Timeout.InfiniteTimeSpan);
            Connections++;
            return WebSocket.CreateFromStream(client.GetStream(), false, null, Timeout.InfiniteTimeSpan);
        }

        /// <summary>Lit le prochain message complet reçu du client.</summary>
        public async Task<byte[]> ReceiveAsync()
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            using (var bytes = new MemoryStream())
            {
                var buffer = new byte[1024];
                WebSocketReceiveResult result;
                do
                {
                    result = await Server.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return null;
                    }

                    if (result.MessageType != WebSocketMessageType.Binary)
                    {
                        throw new InvalidDataException("le client doit écrire en binaire");
                    }

                    bytes.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                return bytes.ToArray();
            }
        }

        /// <summary>Lit la prochaine enveloppe et rend son cid (requêtes match_join et match_leave).</summary>
        public async Task<string> ReceiveCidAsync()
        {
            byte[] bytes = await ReceiveAsync().ConfigureAwait(false);
            var r = new ProtoReader(bytes, 0, bytes.Length);
            string cid = string.Empty;
            while (!r.AtEnd && r.NextField(out int field, out WireType type))
            {
                bool ok = field == 1 ? r.String(out cid) : r.Skip(field, type);
                if (!ok)
                {
                    break;
                }
            }

            return cid;
        }

        /// <summary>Envoie un message binaire au client, en <paramref name="fragments"/> trames.</summary>
        public async Task SendAsync(byte[] message, int fragments = 1, WebSocketMessageType type = WebSocketMessageType.Binary)
        {
            int size = (message.Length + fragments - 1) / fragments;
            for (int offset = 0, i = 0; i < fragments; i++, offset += size)
            {
                int count = Math.Max(0, Math.Min(size, message.Length - offset));
                await Server.SendAsync(new ArraySegment<byte>(message, offset, count), type, i == fragments - 1, CancellationToken.None).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            foreach (IDisposable owned in _owned)
            {
                owned.Dispose();
            }
        }
    }
}
