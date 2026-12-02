using System.Threading;
using System.Threading.Tasks;

namespace Game.Net
{
    /// <summary>Identifiants des RPC de docs/rpc.md.</summary>
    public static class RpcIds
    {
        public const string GetProfile = "rpc_get_profile";
        public const string EnterCell = "rpc_enter_cell";
        public const string RequestEncounter = "rpc_request_encounter";
        public const string CompleteEncounter = "rpc_complete_encounter";
        public const string CreateSquad = "rpc_create_squad";
        public const string JoinSquad = "rpc_join_squad";
        public const string GetLeaderboard = "rpc_get_leaderboard";
    }

    /// <summary>Ce que le transport a obtenu, avant toute lecture du corps.</summary>
    public enum RpcStatus
    {
        /// <summary>HTTP 200 : le corps est la sortie du RPC ou <c>{ "error": … }</c> (docs/rpc.md).</summary>
        Ok = 0,

        /// <summary>HTTP 401 : pas de session valide.</summary>
        Unauthenticated = 1,

        /// <summary>Serveur injoignable, délai dépassé, HTTP 5xx ou panne interne : hors connexion.</summary>
        Unavailable = 2,

        /// <summary>Autre refus du serveur (HTTP 4xx, RPC inconnu) : erreur non prévue par le contrat.</summary>
        Rejected = 3,
    }

    public readonly struct RpcReply
    {
        private RpcReply(RpcStatus status, string body, string detail)
        {
            Status = status;
            Body = body;
            Detail = detail;
        }

        public RpcStatus Status { get; }

        /// <summary>Corps JSON, pour <see cref="RpcStatus.Ok"/> seulement.</summary>
        public string Body { get; }

        /// <summary>Détail pour les journaux. Jamais de jeton ni de coordonnées.</summary>
        public string Detail { get; }

        public static RpcReply Ok(string body)
        {
            return new RpcReply(RpcStatus.Ok, body, null);
        }

        public static RpcReply Failed(RpcStatus status, string detail)
        {
            return new RpcReply(status, null, detail);
        }
    }

    /// <summary>
    /// Transport des RPC, sans rien savoir de leur contenu. Implémenté par
    /// <c>NakamaRpcTransport</c> sur le SDK Nakama et, dans les tests, en mémoire ou en HTTP pur.
    /// Une implémentation rend un <see cref="RpcReply"/> plutôt que de lever une exception, et ne
    /// rejoue rien elle-même : les nouvelles tentatives sont décidées par <c>RpcBackend</c>.
    /// </summary>
    public interface IRpcTransport
    {
        /// <summary>Ouvre ou renouvelle la session du joueur (identifiant d'appareil). Le corps rendu est ignoré.</summary>
        Task<RpcReply> AuthenticateAsync(CancellationToken cancellationToken);

        /// <summary>Appelle un RPC avec la session courante. <paramref name="jsonPayload"/> est un objet JSON.</summary>
        Task<RpcReply> CallAsync(string rpcId, string jsonPayload, CancellationToken cancellationToken);
    }
}
