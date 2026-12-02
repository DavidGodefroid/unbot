using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>Jeton de session à jour pour le socket temps réel.</summary>
    public sealed class SessionTokenSourceTests
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        private string _token;
        private int _authentications;
        private Func<string> _issue;
        private RpcReply _reply = RpcReply.Ok("{}");

        /// <summary>JWT non signé de Nakama (<c>exp</c> en secondes Unix), base64url sans remplissage.</summary>
        internal static string Jwt(DateTimeOffset expiry, string user = "u")
        {
            static string B64(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return B64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}") + "." +
                B64("{\"tid\":\"" + user + "\",\"uid\":\"" + user + "\",\"exp\":" + expiry.ToUnixTimeSeconds() + "}") + ".signature";
        }

        [SetUp]
        public void SetUp()
        {
            _token = null;
            _authentications = 0;
            _issue = () => Jwt(Now.AddSeconds(60), "neuf");
            _reply = RpcReply.Ok("{}");
        }

        [Test]
        public void ReadsTheExpiryOfANakamaToken()
        {
            Assert.IsTrue(SessionTokenSource.TryReadExpiry(Jwt(Now.AddSeconds(60)), out DateTimeOffset expiry));
            Assert.AreEqual(Now.AddSeconds(60), expiry);

            // Charge utile dont la longueur exige du remplissage base64 : 1 et 2 caractères manquants.
            Assert.IsTrue(SessionTokenSource.TryReadExpiry(Jwt(Now, "ab"), out expiry));
            Assert.AreEqual(Now, expiry);
            Assert.IsTrue(SessionTokenSource.TryReadExpiry(Jwt(Now, "abc"), out expiry));
            Assert.AreEqual(Now, expiry);

            Assert.IsFalse(SessionTokenSource.TryReadExpiry(null, out _));
            Assert.IsFalse(SessionTokenSource.TryReadExpiry("invalide", out _));
            Assert.IsFalse(SessionTokenSource.TryReadExpiry("a.b", out _));
            Assert.IsFalse(SessionTokenSource.TryReadExpiry("a.%%%.c", out _), "base64 invalide");
            Assert.IsFalse(SessionTokenSource.TryReadExpiry("a.e30.c", out _), "pas de champ exp");
            Assert.IsFalse(SessionTokenSource.TryReadExpiry("a.bm9u.c", out _), "pas du JSON");
        }

        [Test]
        public void AFreshTokenIsUsedAsIs()
        {
            _token = Jwt(Now.AddSeconds(16));
            Assert.AreEqual(_token, Get(Source()));
            Assert.AreEqual(0, _authentications);
        }

        [Test]
        public void AnExpiredTokenIsRenewedBeforeConnecting()
        {
            // Dernier RPC il y a plus d'une minute : le jeton de 60 s a expiré.
            _token = Jwt(Now.AddSeconds(-5), "ancien");
            SessionTokenSource source = Source();

            Assert.AreEqual(Jwt(Now.AddSeconds(60), "neuf"), Get(source));
            Assert.AreEqual(1, _authentications);
            Assert.AreEqual(1, source.Renewals);
            Get(source);
            Assert.AreEqual(1, _authentications, "le jeton renouvelé sert ensuite tel quel");
        }

        [Test]
        public void ATokenExpiringWithinTheMarginIsRenewed()
        {
            _token = Jwt(Now.AddSeconds(15));
            Get(Source());
            Assert.AreEqual(1, _authentications, "15 s de marge : un jeton qui expire dans 15 s est renouvelé");

            _authentications = 0;
            _token = Jwt(Now.AddSeconds(30));
            SessionTokenSource source = Source();
            source.Margin = TimeSpan.FromSeconds(30);
            Get(source);
            Assert.AreEqual(1, _authentications, "la marge est réglable");
        }

        [Test]
        public void AMissingOrUnreadableTokenIsRenewed()
        {
            Get(Source());
            Assert.AreEqual(1, _authentications, "pas encore de session");

            _token = "invalide.invalide.invalide";
            Get(Source());
            Assert.AreEqual(2, _authentications, "jeton illisible");
        }

        [Test]
        public void InvalidateForcesOneRenewalOfAValidLookingToken()
        {
            _token = Jwt(Now.AddSeconds(60), "revoque");
            _issue = () => Jwt(Now.AddSeconds(60), "neuf");
            SessionTokenSource source = Source();
            source.Invalidate();

            Assert.AreEqual(Jwt(Now.AddSeconds(60), "neuf"), Get(source));
            Get(source);
            Assert.AreEqual(1, _authentications);
        }

        [Test]
        public void AFailedRenewalThrowsAndTheNextCallTriesAgain()
        {
            _reply = RpcReply.Failed(RpcStatus.Unavailable, "hors connexion");
            SessionTokenSource source = Source();

            var e = Assert.Throws<SessionUnavailableException>(() => Get(source));
            Assert.AreEqual(RpcStatus.Unavailable, e.Status);
            Assert.IsNull(_token, "rien d'émis");

            _reply = RpcReply.Ok("{}");
            Assert.AreEqual(Jwt(Now.AddSeconds(60), "neuf"), Get(source));
            Assert.AreEqual(2, _authentications);
        }

        [Test]
        public void ARenewalThatYieldsNoValidTokenThrows()
        {
            _issue = () => Jwt(Now.AddSeconds(-1));
            var e = Assert.Throws<SessionUnavailableException>(() => Get(Source()));
            Assert.AreEqual(RpcStatus.Unauthenticated, e.Status);
        }

        [Test]
        public void ConcurrentCallsShareOneRenewal()
        {
            var gate = new TaskCompletionSource<RpcReply>();
            int calls = 0;
            var source = new SessionTokenSource(() => _token, _ =>
            {
                calls++;
                return gate.Task.ContinueWith(t =>
                {
                    _token = Jwt(Now.AddSeconds(60));
                    return t.Result;
                }, TaskScheduler.Default);
            }, () => Now);

            Task<string> first = source.GetAsync(CancellationToken.None);
            Task<string> second = source.GetAsync(CancellationToken.None);
            gate.SetResult(RpcReply.Ok("{}"));

            Assert.AreEqual(first.Result, second.Result);
            Assert.AreEqual(1, calls);
        }

        [Test]
        public void BuiltOnTheRpcTransportItRenewsItsSession()
        {
            var transport = new FakeRpcTransport();
            var source = new SessionTokenSource(transport, () => transport.Authentications > 0 ? Jwt(Now.AddSeconds(60)) : null, () => Now);

            Assert.AreEqual(Jwt(Now.AddSeconds(60)), Get(source));
            Assert.AreEqual(1, transport.Authentications);
            Assert.Throws<ArgumentNullException>(() => new SessionTokenSource((IRpcTransport)null, () => null));
            Assert.Throws<ArgumentNullException>(() => new SessionTokenSource(null, _ => Task.FromResult(_reply)));
            Assert.Throws<ArgumentNullException>(() => new SessionTokenSource(() => null, null));
        }

        private static string Get(SessionTokenSource source)
        {
            try
            {
                return source.GetAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (AggregateException e)
            {
                throw e.InnerException;
            }
        }

        private SessionTokenSource Source() => new SessionTokenSource(() => _token, _ =>
        {
            _authentications++;
            if (_reply.Status == RpcStatus.Ok)
            {
                _token = _issue();
            }

            return Task.FromResult(_reply);
        }, () => Now);
    }
}
