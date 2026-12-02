using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Json;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>
    /// <see cref="IRpcTransport"/> de TEST, en HTTP pur, contre un vrai serveur Nakama : même
    /// protocole que le SDK (authentification par appareil avec la clé de serveur, puis
    /// <c>POST /v2/rpc/&lt;id&gt;</c> dont le corps est l'entrée sous forme de chaîne JSON et dont la
    /// réponse porte la sortie dans <c>payload</c>). Ne sert qu'aux tests de bout en bout.
    /// </summary>
    internal sealed class HttpRpcTransport : IRpcTransport, IDisposable
    {
        private readonly HttpClient _http = new HttpClient();
        private readonly string _baseUrl;
        private readonly string _serverKey;
        private readonly string _deviceId;
        private string _token;

        public HttpRpcTransport(string baseUrl, string serverKey, string deviceId)
        {
            _baseUrl = baseUrl.TrimEnd('/');
            _serverKey = serverKey;
            _deviceId = deviceId;
        }

        public int Authentications { get; private set; }

        public string BaseUrl => _baseUrl;

        /// <summary>Jeton de session, pour le socket temps réel ; null avant l'authentification.</summary>
        public string Token => _token;

        /// <summary>Nombre de réponses à perdre : la requête atteint le serveur, mais le client ne voit qu'une coupure.</summary>
        public int ResponsesToLose { get; set; }

        /// <summary>Remplace le jeton de session par un jeton que le serveur refusera (HTTP 401).</summary>
        public void CorruptSession()
        {
            _token = "invalide.invalide.invalide";
        }

        public async Task<RpcReply> AuthenticateAsync(CancellationToken cancellationToken)
        {
            Authentications++;
            string basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(_serverKey + ":"));
            string body = new JsonWriter().BeginObject().Name("id").Value(_deviceId).EndObject().ToString();
            RpcReply reply = await Post("/v2/account/authenticate/device?create=true", new AuthenticationHeaderValue("Basic", basic), body, cancellationToken).ConfigureAwait(false);
            if (reply.Status == RpcStatus.Ok)
            {
                _token = JsonValue.Parse(reply.Body).Get("token").AsString();
            }

            return reply;
        }

        public async Task<RpcReply> CallAsync(string rpcId, string jsonPayload, CancellationToken cancellationToken)
        {
            if (_token == null)
            {
                return RpcReply.Failed(RpcStatus.Unauthenticated, "pas de session");
            }

            string body = new JsonWriter().Value(jsonPayload).ToString();
            RpcReply reply = await Post("/v2/rpc/" + rpcId, new AuthenticationHeaderValue("Bearer", _token), body, cancellationToken).ConfigureAwait(false);
            if (ResponsesToLose > 0)
            {
                ResponsesToLose--;
                return RpcReply.Failed(RpcStatus.Unavailable, "réponse perdue (test)");
            }

            return reply.Status == RpcStatus.Ok ? RpcReply.Ok(JsonValue.Parse(reply.Body).Get("payload").AsString()) : reply;
        }

        public void Dispose()
        {
            _http.Dispose();
        }

        private async Task<RpcReply> Post(string path, AuthenticationHeaderValue authorization, string body, CancellationToken cancellationToken)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + path))
                {
                    request.Headers.Authorization = authorization;
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        int status = (int)response.StatusCode;
                        return status == 200 ? RpcReply.Ok(text)
                            : RpcReply.Failed(status == 401 ? RpcStatus.Unauthenticated : status >= 500 ? RpcStatus.Unavailable : RpcStatus.Rejected, "HTTP " + status + " : " + text);
                    }
                }
            }
            catch (HttpRequestException e)
            {
                return RpcReply.Failed(RpcStatus.Unavailable, e.Message);
            }
            catch (OperationCanceledException e)
            {
                return RpcReply.Failed(RpcStatus.Unavailable, e.Message);
            }
        }
    }
}
