using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Json;

namespace Game.Net
{
    /// <summary>Le jeton de session n'a pas pu être renouvelé : pas de (re)connexion temps réel.</summary>
    public sealed class SessionUnavailableException : Exception
    {
        public SessionUnavailableException(RpcStatus status, string detail)
            : base("Session Nakama indisponible (" + status + ") : " + detail)
        {
            Status = status;
        }

        public RpcStatus Status { get; }
    }

    /// <summary>
    /// Jeton de session À JOUR pour le socket temps réel (<c>ProtobufMatchSocket.Connector</c>).
    /// Nakama vérifie le jeton à l'ouverture de la WebSocket ; le serveur de développement émet des
    /// jetons de 60 s : sans renouvellement, une reprise plus d'une minute après le dernier RPC
    /// serait refusée. Le jeton courant est celui de la session des RPC (<c>NakamaRpcTransport</c>) ;
    /// s'il manque, ne se lit pas, ou expire dans moins de <see cref="Margin"/>, la session est
    /// renouvelée par <see cref="IRpcTransport.AuthenticateAsync"/>, comme <c>RpcBackend</c> le fait
    /// après un refus (jeton de rafraîchissement, sinon identifiant d'appareil).
    /// <see cref="Invalidate"/> force ce renouvellement au prochain appel : à faire quand le serveur
    /// a refusé une ouverture (horloge de l'appareil fausse, jeton révoqué). Les appels simultanés
    /// partagent un seul renouvellement. Le jeton n'est jamais journalisé.
    /// </summary>
    public sealed class SessionTokenSource
    {
        private readonly Func<string> _current;
        private readonly Func<CancellationToken, Task<RpcReply>> _authenticate;
        private readonly Func<DateTimeOffset> _utcNow;
        private readonly object _gate = new object();
        private Task<string> _renewal;
        private bool _invalid;

        /// <param name="current">Jeton de session courant, <c>null</c> s'il n'y en a pas ; lu depuis un thread quelconque.</param>
        /// <param name="authenticate">Renouvelle la session ; ensuite <paramref name="current"/> rend le nouveau jeton.</param>
        /// <param name="utcNow">Date courante ; <c>null</c> : l'horloge du système.</param>
        public SessionTokenSource(Func<string> current, Func<CancellationToken, Task<RpcReply>> authenticate, Func<DateTimeOffset> utcNow = null)
        {
            _current = current ?? throw new ArgumentNullException(nameof(current));
            _authenticate = authenticate ?? throw new ArgumentNullException(nameof(authenticate));
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>Sur le transport des RPC : sa session est celle que l'on renouvelle.</summary>
        public SessionTokenSource(IRpcTransport transport, Func<string> current, Func<DateTimeOffset> utcNow = null)
            : this(current, (transport ?? throw new ArgumentNullException(nameof(transport))).AuthenticateAsync, utcNow)
        {
        }

        /// <summary>Durée de validité restante en deçà de laquelle le jeton est renouvelé (délai d'ouverture
        /// de la WebSocket et écart d'horloge avec le serveur).</summary>
        public TimeSpan Margin { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>Renouvellements demandés au transport.</summary>
        public int Renewals { get; private set; }

        /// <summary>Date d'expiration (<c>exp</c>) d'un JWT, sans vérifier sa signature. Faux s'il est illisible.</summary>
        public static bool TryReadExpiry(string jwt, out DateTimeOffset expiry)
        {
            expiry = default;
            string[] parts = jwt?.Split('.');
            if (parts == null || parts.Length != 3)
            {
                return false;
            }

            try
            {
                string payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
                long exp = JsonValue.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload))).Get("exp").AsLong();
                expiry = DateTimeOffset.FromUnixTimeSeconds(exp);
                return true;
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>Le prochain <see cref="GetAsync"/> renouvelle la session, même si le jeton paraît valide.</summary>
        public void Invalidate()
        {
            lock (_gate)
            {
                _invalid = true;
            }
        }

        /// <summary>Jeton valide pour au moins <see cref="Margin"/> ; renouvelle la session au besoin.</summary>
        /// <exception cref="SessionUnavailableException">Le renouvellement a échoué, ou n'a pas donné de jeton valide.</exception>
        public Task<string> GetAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                string token = _current();
                if (!_invalid && IsFresh(token))
                {
                    return Task.FromResult(token);
                }

                if (_renewal == null || _renewal.IsCompleted)
                {
                    _invalid = false;
                    Renewals++;
                    _renewal = Renew(cancellationToken);
                }

                return _renewal;
            }
        }

        private bool IsFresh(string token) =>
            !string.IsNullOrEmpty(token) && TryReadExpiry(token, out DateTimeOffset expiry) && expiry - Margin > _utcNow();

        private async Task<string> Renew(CancellationToken cancellationToken)
        {
            RpcReply reply = await _authenticate(cancellationToken).ConfigureAwait(false);
            if (reply.Status != RpcStatus.Ok)
            {
                throw new SessionUnavailableException(reply.Status, reply.Detail);
            }

            string token = _current();
            if (!IsFresh(token))
            {
                throw new SessionUnavailableException(RpcStatus.Unauthenticated, "jeton renouvelé absent ou déjà expiré");
            }

            return token;
        }
    }
}
