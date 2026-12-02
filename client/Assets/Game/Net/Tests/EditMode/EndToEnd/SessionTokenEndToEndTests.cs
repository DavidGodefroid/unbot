using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Game.Net.Json;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>
    /// Reprise du socket temps réel après l'expiration du jeton de session, contre un VRAI Nakama
    /// (ignoré sans <c>UNBOT_E2E_URL</c>, voir <see cref="RealServerTests"/>). Le test attend que le
    /// jeton expire réellement : il est ignoré si le serveur émet des jetons de plus de
    /// <see cref="MaxWaitSeconds"/> s (lancer Nakama avec <c>NAKAMA_SESSION_TOKEN_EXPIRY_SEC=20</c>).
    /// </summary>
    public sealed class SessionTokenEndToEndTests
    {
        private const int MaxWaitSeconds = 90;

        [Test]
        public void TheSocketResumesTheMatchWithARenewedTokenAfterTheOldOneExpired()
        {
            using (HttpRpcTransport host = RealServerTests.Connect())
            {
                Assert.AreEqual(RpcStatus.Ok, host.AuthenticateAsync(CancellationToken.None).Result.Status);
                string expired = host.Token;
                Assert.IsTrue(SessionTokenSource.TryReadExpiry(expired, out DateTimeOffset expiry), "jeton de Nakama lisible");
                double wait = (expiry - DateTimeOffset.UtcNow).TotalSeconds + 2;
                if (wait > MaxWaitSeconds)
                {
                    Assert.Ignore("jetons de " + (int)wait + " s : lancer Nakama avec NAKAMA_SESSION_TOKEN_EXPIRY_SEC=20 pour ce test.");
                }

                RpcReply created = host.CallAsync("rpc_create_squad", "{\"cell\":\"" + RealServerTests.Cell + "\"}", CancellationToken.None).Result;
                Assert.AreEqual(RpcStatus.Ok, created.Status, created.Detail);
                string matchId = JsonValue.Parse(created.Body).Get("match_id").AsString();

                var tokens = new SessionTokenSource(host, () => host.Token);
                var socket = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(new Uri(host.BaseUrl), tokens));
                using (socket)
                {
                    Assert.IsTrue(socket.ConnectAsync(CancellationToken.None).Wait(15000));
                    string self = socket.JoinMatchAsync(matchId, CancellationToken.None).Result.LocalUserId;
                    Assert.AreEqual(0, tokens.Renewals, "jeton encore valide : pas de renouvellement");

                    // Partie en cours, sans RPC, jusqu'à l'expiration ; puis la connexion est perdue.
                    Thread.Sleep(TimeSpan.FromSeconds(Math.Max(0, wait)));
                    Assert.IsTrue(socket.CloseAsync(CancellationToken.None).Wait(15000));

                    // Sans renouvellement, la reprise serait refusée : c'est le défaut corrigé.
                    using (var stale = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(new Uri(host.BaseUrl), _ => Task.FromResult(expired))))
                    {
                        var refused = Assert.Throws<AggregateException>(() => stale.ConnectAsync(CancellationToken.None).Wait(15000));
                        Assert.IsInstanceOf<WebSocketException>(refused.InnerException, "Nakama refuse un jeton expiré");
                    }

                    Assert.IsTrue(socket.ConnectAsync(CancellationToken.None).Wait(15000), "reprise");
                    Assert.AreEqual(1, tokens.Renewals, "jeton renouvelé avant l'ouverture");
                    Assert.AreNotEqual(expired, host.Token);
                    Assert.AreEqual(self, socket.JoinMatchAsync(matchId, CancellationToken.None).Result.LocalUserId, "même joueur, même match");
                    Assert.IsTrue(socket.LeaveMatchAsync(matchId, CancellationToken.None).Wait(15000));
                }
            }
        }
    }
}
