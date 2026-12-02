using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Net.Match
{
    /// <summary>Ouverture de la WebSocket de <see cref="ProtobufMatchSocket"/> par <see cref="ClientWebSocket"/>.</summary>
    public sealed partial class ProtobufMatchSocket
    {
        /// <summary>
        /// Ouvre la WebSocket temps réel de <paramref name="server"/> (adresse <c>http</c> ou <c>https</c>
        /// de l'API) en Protobuf, jeton de session dans <c>Authorization: Bearer</c> (<c>socket_ws.go</c>).
        /// </summary>
        public static Func<CancellationToken, Task<WebSocket>> Connector(Uri server, Func<CancellationToken, Task<string>> token)
        {
            Uri uri = RealtimeUri(server);
            return async cancellationToken =>
            {
                string bearer = await token(cancellationToken).ConfigureAwait(false);
                var socket = new ClientWebSocket();
                try
                {
                    socket.Options.SetRequestHeader("Authorization", "Bearer " + bearer);
                    await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
                    return socket;
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        /// <summary>
        /// Comme <see cref="Connector(Uri, Func{CancellationToken, Task{string}})"/>, avec le jeton À JOUR
        /// de <paramref name="tokens"/> : chaque ouverture, reprise comprise, renouvelle la session si son
        /// jeton expire. Une ouverture refusée ou impossible invalide le jeton : l'essai suivant de la
        /// reprise (<c>MatchTransport</c>) repart d'une session renouvelée. Production :
        /// <c>Connector(serveur, nakamaRpcTransport.SessionTokens)</c>.
        /// </summary>
        public static Func<CancellationToken, Task<WebSocket>> Connector(Uri server, SessionTokenSource tokens)
        {
            if (tokens == null)
            {
                throw new ArgumentNullException(nameof(tokens));
            }

            Func<CancellationToken, Task<WebSocket>> open = Connector(server, tokens.GetAsync);
            return async cancellationToken =>
            {
                try
                {
                    return await open(cancellationToken).ConfigureAwait(false);
                }
                catch (WebSocketException)
                {
                    tokens.Invalidate();
                    throw;
                }
            };
        }

        /// <summary><c>ws://hôte:port/ws?format=protobuf&amp;status=false</c>, <c>wss</c> pour <c>https</c>.</summary>
        public static Uri RealtimeUri(Uri server)
        {
            if (server == null || (server.Scheme != Uri.UriSchemeHttp && server.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("adresse http ou https attendue", nameof(server));
            }

            return new UriBuilder(server)
            {
                Scheme = server.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
                Path = server.AbsolutePath.TrimEnd('/') + "/ws",
                Query = "format=protobuf&status=false",
            }.Uri;
        }
    }
}
