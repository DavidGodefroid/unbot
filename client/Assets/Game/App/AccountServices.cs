using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net;
using Game.Net.Json;
using Game.Presentation;
using UnityEngine;

namespace Game.App
{
    /// <summary>
    /// Compte sur le serveur Nakama (écran Compte). ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// <list type="bullet">
    /// <item>Liaison Apple ou Google : <see cref="AccountOutcome.Unavailable"/>. Le transport sait lier
    /// un jeton (<c>LinkAppleAsync</c>, <c>LinkGoogleAsync</c>), mais l'intégration de Sign in with
    /// Apple et de Google Sign-In, qui fournit ce jeton, est un autre lot (service tiers : décision humaine).</item>
    /// <item>Suppression : <c>DeleteAccountAsync</c> (le transport oublie aussi la session et l'identifiant d'appareil).</item>
    /// <item>Export : <c>rpc_export_data</c> (docs/rpc.md), refusé si son <c>api_version</c> est mal
    /// formée ou d'un autre majeur (<see cref="ExportReply"/>), puis écrit tel quel dans
    /// <c>Application.persistentDataPath/unbot-export.json</c>, dossier privé de l'application, que le
    /// joueur ne peut pas ouvrir : le contenu est aussi rendu, affiché et copiable (écran Compte).
    /// Feuille de partage du système : rien en standard dans Unity 6000.3, demande un greffon natif
    /// (décision humaine).</item>
    /// </list>
    /// </summary>
    public sealed class NakamaAccountService : IAccountService
    {
        public const string ExportFileName = "unbot-export.json";

        private readonly NakamaRpcTransport _transport;

        public NakamaAccountService(NakamaRpcTransport transport)
        {
            _transport = transport;
        }

        public Task<AccountOutcome> LinkAsync(AccountProvider provider, CancellationToken cancellationToken)
        {
            return Task.FromResult(AccountOutcome.Unavailable);
        }

        public async Task<AccountOutcome> DeleteAsync(CancellationToken cancellationToken)
        {
            RpcReply reply = await _transport.DeleteAccountAsync(cancellationToken);
            return Outcome(reply.Status);
        }

        public async Task<(AccountOutcome Outcome, string Location, string Content)> ExportAsync(CancellationToken cancellationToken)
        {
            RpcReply reply = await _transport.CallAsync("rpc_export_data", "{}", cancellationToken);
            if (reply.Status != RpcStatus.Ok)
            {
                return (Outcome(reply.Status), null, null);
            }

            AccountOutcome outcome = ExportReply.Check(reply.Body);
            if (outcome != AccountOutcome.Done)
            {
                return (outcome, null, null);
            }

            string path = Path.Combine(Application.persistentDataPath, ExportFileName);
            File.WriteAllText(path, reply.Body);
            return (AccountOutcome.Done, path, reply.Body);
        }

        private static AccountOutcome Outcome(RpcStatus status)
        {
            return status == RpcStatus.Ok ? AccountOutcome.Done
                : status == RpcStatus.Unavailable ? AccountOutcome.Offline
                : AccountOutcome.Failed;
        }
    }

    /// <summary>Lecture d'une réponse de <c>rpc_export_data</c> selon docs/rpc.md.</summary>
    public static class ExportReply
    {
        /// <summary>Erreur du contrat, JSON illisible, <c>api_version</c> absente, mal formée ou d'un
        /// autre majeur : pas d'export ; sinon <see cref="AccountOutcome.Done"/>.</summary>
        public static AccountOutcome Check(string body)
        {
            try
            {
                JsonValue json = JsonValue.Parse(body);
                if (RpcErrors.TryRead(json, out BackendErrorCode code, out _))
                {
                    return code == BackendErrorCode.Offline ? AccountOutcome.Offline : AccountOutcome.Failed;
                }

                return json.TryGet("api_version", out JsonValue version) && ApiVersion.IsCompatible(version.AsString())
                    ? AccountOutcome.Done
                    : AccountOutcome.Failed;
            }
            catch (JsonFormatException)
            {
                return AccountOutcome.Failed;
            }
        }
    }

    /// <summary>Compte du build de test M2 ou du mode hors connexion : aucun serveur, rien à faire.</summary>
    public sealed class OfflineAccountService : IAccountService
    {
        public Task<AccountOutcome> LinkAsync(AccountProvider provider, CancellationToken cancellationToken) => Task.FromResult(AccountOutcome.Offline);

        public Task<AccountOutcome> DeleteAsync(CancellationToken cancellationToken) => Task.FromResult(AccountOutcome.Offline);

        public Task<(AccountOutcome Outcome, string Location, string Content)> ExportAsync(CancellationToken cancellationToken) => Task.FromResult((AccountOutcome.Offline, (string)null, (string)null));
    }
}
