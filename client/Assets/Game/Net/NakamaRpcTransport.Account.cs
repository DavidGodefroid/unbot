using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Json;
using Nakama;

namespace Game.Net
{
    /// <content>
    /// Compte du joueur (section 6, « Comptes » ; section 7, « Vie privée » ; écran Réglages).
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Les jetons Apple et Google sont fournis par l'appelant :
    /// l'intégration de « Sign in with Apple » et de Google Sign-In est un autre lot, et le serveur
    /// doit être configuré pour les vérifier. Observé contre Nakama 3.42.0 : un jeton de
    /// fournisseur refusé revient en HTTP 401, donc en <see cref="RpcStatus.Unauthenticated"/>, comme
    /// une session expirée ; le détail les distingue. Un compte déjà lié ailleurs revient en
    /// <see cref="RpcStatus.Rejected"/> (non observé).
    /// Vie privée (section 7, #272) : le SDK 3.23.0 passe <c>importEmail = true</c> par défaut aux
    /// liaisons et authentifications Apple et Google, et Nakama 3.42.0 enregistre alors l'adresse
    /// électronique du compte. Tout appel de ce genre passe donc <c>importEmail: false</c>, ce que
    /// vérifie <c>Tests/EditMode/Core/ProviderEmailImportTests.cs</c>. Le nom et la photo d'un compte
    /// Google sont, eux, enregistrés par le serveur quel que soit ce paramètre : voir client/README.md.
    /// </content>
    public sealed partial class NakamaRpcTransport
    {
        /// <summary>Lie le compte à un compte Apple. <paramref name="identityToken"/> : jeton d'identité rendu par Sign in with Apple.</summary>
        public Task<RpcReply> LinkAppleAsync(string identityToken, CancellationToken cancellationToken)
        {
            return WithSession(session => _client.LinkAppleAsync(session, identityToken, importEmail: false, retryConfiguration: NoRetry, canceller: cancellationToken), cancellationToken);
        }

        /// <summary>Lie le compte à un compte Google. <paramref name="idToken"/> : jeton OAuth rendu par Google Sign-In.</summary>
        public Task<RpcReply> LinkGoogleAsync(string idToken, CancellationToken cancellationToken)
        {
            return WithSession(session => _client.LinkGoogleAsync(session, idToken, importEmail: false, retryConfiguration: NoRetry, canceller: cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Supprime le compte sur le serveur (<c>DELETE /v2/account</c>), puis oublie la session et
        /// l'identifiant d'appareil : le lancement suivant crée un compte neuf. Irréversible : à
        /// n'appeler qu'après une confirmation explicite du joueur.
        /// </summary>
        public Task<RpcReply> DeleteAccountAsync(CancellationToken cancellationToken)
        {
            return OnMainThread(async () =>
            {
                ISession session = _session ?? Restore() ?? await SignIn(cancellationToken);
                await _client.DeleteAccountAsync(session, NoRetry, cancellationToken);
                ForgetSession();
                DeviceIdentity.Forget(_store);
                return RpcReply.Ok("{}");
            });
        }

        /// <summary>
        /// Ce que l'API CLIENT de Nakama sait rendre du compte (<c>GET /v2/account</c>), en JSON :
        /// identifiant, pseudonyme, date de création, identifiants d'appareil, liaisons. CE N'EST PAS
        /// l'export complet de la section 7 : la progression vient de <c>rpc_get_profile</c>, et
        /// l'historique des rencontres n'est lisible par aucun appel client. L'export de compte de
        /// Nakama n'existe que dans l'API de la console d'administration : il faut un RPC serveur.
        /// </summary>
        public Task<RpcReply> ReadAccountAsync(CancellationToken cancellationToken)
        {
            return OnMainThread(async () =>
            {
                ISession session = _session ?? Restore() ?? await SignIn(cancellationToken);
                IApiAccount account = await _client.GetAccountAsync(session, NoRetry, cancellationToken);
                IApiUser user = account.User;
                JsonWriter json = new JsonWriter().BeginObject()
                    .Name("user_id").Value(user.Id)
                    .Name("username").Value(user.Username)
                    .Name("display_name").Value(user.DisplayName)
                    .Name("create_time").Value(user.CreateTime)
                    .Name("apple_linked").Value(!string.IsNullOrEmpty(user.AppleId))
                    .Name("google_linked").Value(!string.IsNullOrEmpty(user.GoogleId))
                    .Name("device_ids").BeginArray();
                if (account.Devices != null)
                {
                    foreach (IApiAccountDevice device in account.Devices)
                    {
                        json.Value(device.Id);
                    }
                }

                return RpcReply.Ok(json.EndArray().EndObject().ToString());
            });
        }

        private Task<RpcReply> WithSession(Func<ISession, Task> action, CancellationToken cancellationToken)
        {
            return OnMainThread(async () =>
            {
                ISession session = _session ?? Restore() ?? await SignIn(cancellationToken);
                await action(session);
                return RpcReply.Ok("{}");
            });
        }
    }
}
