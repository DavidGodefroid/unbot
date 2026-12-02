using System;
using System.Threading;
using System.Threading.Tasks;
using Nakama;

namespace Game.Net
{
    /// <summary>
    /// <see cref="IRpcTransport"/> sur le SDK Unity Nakama 3.23.0. ÉCRIT SANS ÉDITEUR, NON COMPILÉ :
    /// les signatures viennent des sources lues au tag (nakama-dotnet v3.23.0 : <c>IClient</c>,
    /// <c>Client</c>, <c>ISession</c>, <c>Session.Restore</c>, <c>ApiResponseException</c>,
    /// <c>RetryConfiguration</c> ; nakama-unity v3.23.0 : <c>UnityWebRequestAdapter</c>).
    /// <list type="bullet">
    /// <item>Connexion anonyme par identifiant d'appareil (<see cref="DeviceIdentity"/>), compte créé au
    /// premier lancement. Les jetons de session sont gardés, en clair, par un
    /// <see cref="SessionVault"/> : une seule écriture par rafraîchissement. Le SDK renouvelle le
    /// jeton de session avec le jeton de rafraîchissement (<c>AutoRefreshSession</c>), et
    /// <see cref="AuthenticateAsync"/> refait le reste. Le serveur de développement émet des jetons
    /// de 60 s (défaut de Nakama, <c>session.token_expiry_sec</c>) : le SDK y rafraîchit donc la
    /// session avant presque chaque RPC.</item>
    /// <item>Aucune nouvelle tentative ici : le SDK en fait quatre par défaut
    /// (<c>GlobalRetryConfiguration</c>), remplacées à chaque appel par <see cref="NoRetry"/>.
    /// C'est <c>RpcBackend</c> qui décide de rejouer.</item>
    /// <item><c>UnityWebRequestAdapter</c> lance une coroutine : chaque appel au SDK est reposté
    /// sur le thread principal. Ne jamais bloquer ce thread en attendant une de ces tâches.</item>
    /// <item>Rien n'est journalisé ici ; le détail d'une erreur ne contient ni jeton ni identifiant d'appareil.</item>
    /// </list>
    /// </summary>
    public sealed partial class NakamaRpcTransport : IRpcTransport
    {
        /// <summary>Code gRPC « UNAUTHENTICATED », rendu par Nakama avec le statut HTTP 401.</summary>
        private const int GrpcUnauthenticated = 16;

        private static readonly RetryConfiguration NoRetry = new RetryConfiguration(0, 0);

        private readonly IClient _client;
        private readonly IKeyValueStore _store;
        private readonly SessionVault _vault;
        private readonly SynchronizationContext _mainThread;
        private ISession _session;
        private SessionTokenSource _tokens;

        /// <summary>À construire sur le thread principal de Unity.</summary>
        public NakamaRpcTransport(IClient client, IKeyValueStore store)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _vault = new SessionVault(store);
            _mainThread = SynchronizationContext.Current;
            _client.ReceivedSessionUpdated += Keep;
        }

        /// <param name="timeoutSeconds">Délai du SDK par requête ; <c>RpcBackend</c> a son propre délai de garde.</param>
        public static NakamaRpcTransport Create(NakamaEndpoint endpoint, IKeyValueStore store, int timeoutSeconds = 5)
        {
            if (endpoint == null)
            {
                throw new ArgumentNullException(nameof(endpoint));
            }

            var client = new Client(endpoint.Scheme, endpoint.Host, endpoint.Port, endpoint.ServerKey, UnityWebRequestAdapter.Instance);
            client.Timeout = timeoutSeconds;
            return new NakamaRpcTransport(client, store);
        }

        /// <summary>
        /// Jeton de session à jour pour le socket temps réel :
        /// <c>ProtobufMatchSocket.Connector(serveur, SessionTokens)</c>. Il lit la session des RPC et la
        /// renouvelle par <see cref="AuthenticateAsync"/> quand son jeton expire.
        /// </summary>
        public SessionTokenSource SessionTokens => _tokens ?? (_tokens = new SessionTokenSource(this, () => Volatile.Read(ref _session)?.AuthToken));

        public Task<RpcReply> AuthenticateAsync(CancellationToken cancellationToken)
        {
            return OnMainThread(async () =>
            {
                await SignIn(cancellationToken);
                return RpcReply.Ok("{}");
            });
        }

        public Task<RpcReply> CallAsync(string rpcId, string jsonPayload, CancellationToken cancellationToken)
        {
            return OnMainThread(async () =>
            {
                ISession session = _session ?? (_session = Restore());
                if (session == null)
                {
                    return RpcReply.Failed(RpcStatus.Unauthenticated, "pas de session");
                }

                IApiRpc reply = await _client.RpcAsync(session, rpcId, jsonPayload, NoRetry, cancellationToken);
                return RpcReply.Ok(reply.Payload);
            });
        }

        /// <summary>Statut HTTP et code gRPC du SDK vers <see cref="RpcStatus"/> (docs/rpc.md, « Erreurs »).</summary>
        private static RpcReply Map(Exception e)
        {
            // Sans tentative restante, le SDK enveloppe une erreur passagère dans TaskCanceledException.
            var api = e as ApiResponseException ?? e.InnerException as ApiResponseException;
            if (api == null)
            {
                return RpcReply.Failed(RpcStatus.Unavailable, e.GetType().Name + " : " + e.Message);
            }

            RpcStatus status = api.StatusCode == 401 || api.GrpcStatusCode == GrpcUnauthenticated ? RpcStatus.Unauthenticated
                : api.StatusCode < 0 || api.StatusCode >= 500 ? RpcStatus.Unavailable
                : RpcStatus.Rejected;
            return RpcReply.Failed(status, "HTTP " + api.StatusCode + ", gRPC " + api.GrpcStatusCode + " : " + api.Message);
        }

        private static async Task<RpcReply> Guarded(Func<Task<RpcReply>> work)
        {
            try
            {
                return await work();
            }
            catch (Exception e)
            {
                return Map(e);
            }
        }

        /// <summary>Renouvelle la session par son jeton de rafraîchissement s'il vaut encore, sinon par
        /// l'identifiant d'appareil. Un refus du rafraîchissement mène à l'identifiant d'appareil.</summary>
        private async Task<ISession> SignIn(CancellationToken cancellationToken)
        {
            ISession session = _session ?? Restore();
            if (session != null && !string.IsNullOrEmpty(session.RefreshToken) && !session.IsRefreshExpired)
            {
                try
                {
                    session = await _client.SessionRefreshAsync(session, null, NoRetry, cancellationToken);
                    Keep(session);
                    return session;
                }
                catch (ApiResponseException e) when (e.StatusCode >= 400 && e.StatusCode < 500)
                {
                    // Jeton de rafraîchissement refusé : on repart de l'identifiant d'appareil.
                }
            }

            session = await _client.AuthenticateDeviceAsync(DeviceIdentity.GetOrCreate(_store), null, true, null, NoRetry, cancellationToken);
            Keep(session);
            return session;
        }

        /// <summary>Session gardée sur l'appareil, ou <c>null</c>. <c>Session.Restore</c> décode le jeton et
        /// lève une exception s'il est abîmé (observé : <c>FormatException</c>) : il est alors oublié.</summary>
        private ISession Restore()
        {
            try
            {
                return _vault.TryLoad(out string authToken, out string refreshToken) ? Session.Restore(authToken, refreshToken) : null;
            }
            catch (Exception)
            {
                ForgetSession();
                return null;
            }
        }

        /// <summary>Appelé par <see cref="SignIn"/> et par <c>ReceivedSessionUpdated</c> du SDK, donc
        /// parfois deux fois pour la même session : le <see cref="SessionVault"/> n'écrit qu'une fois.</summary>
        private void Keep(ISession session)
        {
            _session = session;
            _vault.Save(session.AuthToken, session.RefreshToken);
        }

        private void ForgetSession()
        {
            _session = null;
            _vault.Clear();
        }

        private Task<RpcReply> OnMainThread(Func<Task<RpcReply>> work)
        {
            if (_mainThread == null || SynchronizationContext.Current == _mainThread)
            {
                return Guarded(work);
            }

            var done = new TaskCompletionSource<RpcReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            _mainThread.Post(async _ => done.TrySetResult(await Guarded(work)), null);
            return done.Task;
        }
    }
}
