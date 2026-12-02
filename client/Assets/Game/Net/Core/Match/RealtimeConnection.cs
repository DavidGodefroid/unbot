using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Net.Match
{
    /// <summary>
    /// Une connexion WebSocket du socket temps réel, en messages binaires (ADR 0010, point 1) :
    /// <list type="bullet">
    /// <item>un seul écrivain : <c>WebSocket.SendAsync</c> n'accepte qu'un envoi à la fois, donc une
    /// file et une tâche d'écriture sérialisent les envois de tous les threads, dans l'ordre ;</item>
    /// <item>une boucle de lecture qui réassemble les trames fragmentées, jette un message texte
    /// (compté) et ferme la connexion au-delà de <see cref="MaxMessageBytes"/> ;</item>
    /// <item><see cref="Closed"/> levé une seule fois, quelle que soit la cause (fermeture par le
    /// serveur, erreur réseau, <see cref="CloseAsync"/>, <see cref="Abort"/>).</item>
    /// </list>
    /// <see cref="MessageReceived"/> : sur la tâche de lecture, tampon valable pendant l'appel seulement.
    /// Une exception d'un abonné (<see cref="MessageReceived"/> ou <see cref="Closed"/>) est attrapée et
    /// comptée (<see cref="HandlerErrors"/>) : elle n'arrête ni la lecture ni la fermeture.
    /// </summary>
    public sealed class RealtimeConnection : IDisposable
    {
        /// <summary>Plus grand message accepté du serveur : une trame de match fait moins de 2 Kio.</summary>
        public const int MaxMessageBytes = 64 * 1024;

        private readonly WebSocket _socket;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly ConcurrentQueue<byte[]> _outbox = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closed;
        private int _dropped;
        private int _handlerErrors;

        public RealtimeConnection(WebSocket socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        /// <summary>Message binaire complet reçu : tampon et longueur utile.</summary>
        public event Action<byte[], int> MessageReceived;

        public event Action Closed;

        public bool IsOpen => Volatile.Read(ref _closed) == 0 && _socket.State == WebSocketState.Open;

        /// <summary>Messages texte reçus et jetés : le serveur Protobuf n'écrit que du binaire.</summary>
        public int DroppedTextMessages => Volatile.Read(ref _dropped);

        /// <summary>Exceptions levées par les abonnés, attrapées et jetées.</summary>
        public int HandlerErrors => Volatile.Read(ref _handlerErrors);

        /// <summary>Lance les boucles de lecture et d'écriture.</summary>
        public void Start()
        {
            _ = Task.Run(ReadLoop, CancellationToken.None);
            _ = Task.Run(WriteLoop, CancellationToken.None);
        }

        /// <summary>Met un message binaire en file d'envoi ; sans effet une fois la connexion fermée.</summary>
        public void Enqueue(byte[] message)
        {
            if (Volatile.Read(ref _closed) == 0)
            {
                _outbox.Enqueue(message);
                try
                {
                    _signal.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Dispose entre la lecture de _closed et Release (fenêtre de quelques instructions, non
                    // reproductible par un test) : la connexion est fermée, le message perdu comme après.
                }
            }
        }

        /// <summary>Envoie une trame de fermeture, coupe la connexion et attend que <see cref="Closed"/> ait été
        /// levé, même par la boucle de lecture qui aurait vu la fermeture la première.</summary>
        public async Task CloseAsync(CancellationToken cancellationToken)
        {
            try
            {
                if (IsOpen)
                {
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (IsConnectionError(e))
            {
            }

            Abort();
            await _done.Task.ConfigureAwait(false);
        }

        /// <summary>Coupe la connexion sans trame de fermeture et lève <see cref="Closed"/> au premier appel.</summary>
        public void Abort()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return;
            }

            _stop.Cancel();
            _socket.Abort();
            _socket.Dispose();
            try
            {
                Closed?.Invoke();
            }
#pragma warning disable CA1031 // un abonné fautif ne doit pas empêcher la fermeture d'aboutir
            catch (Exception)
#pragma warning restore CA1031
            {
                Interlocked.Increment(ref _handlerErrors);
            }
            finally
            {
                _done.TrySetResult(true);
            }
        }

        /// <summary><see cref="Abort"/>, puis libère les ressources des boucles.</summary>
        public void Dispose()
        {
            Abort();
            _stop.Dispose();
            _signal.Dispose();
        }

        private static bool IsConnectionError(Exception e) =>
            e is WebSocketException || e is OperationCanceledException || e is ObjectDisposedException || e is IOException;

        private async Task WriteLoop()
        {
            try
            {
                while (true)
                {
                    await _signal.WaitAsync(_stop.Token).ConfigureAwait(false);
                    if (_outbox.TryDequeue(out byte[] message))
                    {
                        await _socket.SendAsync(new ArraySegment<byte>(message), WebSocketMessageType.Binary, true, _stop.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception e) when (IsConnectionError(e))
            {
                Abort();
            }
        }

        private void Deliver(byte[] buffer, int count)
        {
            try
            {
                MessageReceived?.Invoke(buffer, count);
            }
#pragma warning disable CA1031 // un abonné fautif ne doit pas arrêter la lecture sans fermer la connexion
            catch (Exception)
#pragma warning restore CA1031
            {
                Interlocked.Increment(ref _handlerErrors);
            }
        }

        private async Task ReadLoop()
        {
            var buffer = new byte[4096];
            int count = 0;
            try
            {
                while (true)
                {
                    if (count == buffer.Length)
                    {
                        if (buffer.Length >= MaxMessageBytes)
                        {
                            await _socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, string.Empty, _stop.Token).ConfigureAwait(false);
                            break;
                        }

                        Array.Resize(ref buffer, Math.Min(2 * buffer.Length, MaxMessageBytes));
                    }

                    WebSocketReceiveResult result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), _stop.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    count += result.Count;
                    if (result.EndOfMessage)
                    {
                        if (result.MessageType == WebSocketMessageType.Binary)
                        {
                            Deliver(buffer, count);
                        }
                        else
                        {
                            Interlocked.Increment(ref _dropped);
                        }

                        count = 0;
                    }
                }
            }
            catch (Exception e) when (IsConnectionError(e))
            {
            }

            Abort();
        }
    }
}
