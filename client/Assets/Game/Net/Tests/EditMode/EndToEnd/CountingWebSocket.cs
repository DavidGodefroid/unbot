using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>WebSocket qui compte les octets de charge utile reçus et envoyés (en-têtes WebSocket exclus).</summary>
    internal sealed class CountingWebSocket : WebSocket
    {
        private readonly WebSocket _inner;
        private readonly Counter _counter;

        public CountingWebSocket(WebSocket inner, Counter counter)
        {
            _inner = inner;
            _counter = counter;
        }

        public override WebSocketCloseStatus? CloseStatus => _inner.CloseStatus;

        public override string CloseStatusDescription => _inner.CloseStatusDescription;

        public override WebSocketState State => _inner.State;

        public override string SubProtocol => _inner.SubProtocol;

        public override void Abort() => _inner.Abort();

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string statusDescription, CancellationToken cancellationToken) =>
            _inner.CloseAsync(closeStatus, statusDescription, cancellationToken);

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string statusDescription, CancellationToken cancellationToken) =>
            _inner.CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

        public override void Dispose() => _inner.Dispose();

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            WebSocketReceiveResult result = await _inner.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            Interlocked.Add(ref _counter.In, result.Count);
            return result;
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Interlocked.Add(ref _counter.Out, buffer.Count);
            return _inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
        }

        /// <summary>Octets comptés, partagés par les connexions successives d'un même socket.</summary>
        internal sealed class Counter
        {
            public long In;
            public long Out;

            public (long In, long Out) Snapshot() => (Interlocked.Read(ref In), Interlocked.Read(ref Out));
        }
    }
}
