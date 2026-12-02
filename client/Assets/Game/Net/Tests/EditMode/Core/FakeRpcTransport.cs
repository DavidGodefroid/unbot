using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>Transport scénarisé : chaque appel consomme la réponse suivante du scénario, ou
    /// <see cref="Default"/> quand il est vide. Note tout ce qui lui est demandé.</summary>
    internal sealed class FakeRpcTransport : IRpcTransport
    {
        private readonly Queue<Func<CancellationToken, Task<RpcReply>>> _script = new Queue<Func<CancellationToken, Task<RpcReply>>>();

        /// <summary>Identifiants des RPC appelés, dans l'ordre.</summary>
        public List<string> Calls { get; } = new List<string>();

        public List<string> Payloads { get; } = new List<string>();

        public int Authentications { get; private set; }

        public RpcReply AuthReply { get; set; } = RpcReply.Ok("{}");

        /// <summary>Réponse quand le scénario est vide ; par défaut, une panne réseau.</summary>
        public Func<string, RpcReply> Default { get; set; } = id => RpcReply.Failed(RpcStatus.Unavailable, "pas de réseau");

        public static RpcBackendOptions FastOptions(int retries = 1)
        {
            return new RpcBackendOptions { CallTimeout = TimeSpan.FromMilliseconds(150), MaxRetries = retries, RetryDelay = TimeSpan.Zero };
        }

        public static string Error(string code)
        {
            return "{\"error\":{\"code\":\"" + code + "\",\"message\":\"m\"}}";
        }

        public static T Wait<T>(Task<T> task)
        {
            Assert.IsTrue(task.Wait(TimeSpan.FromSeconds(10)), "l'appel ne s'est pas terminé");
            return task.Result;
        }

        public FakeRpcTransport Reply(string body)
        {
            return Then(_ => Task.FromResult(RpcReply.Ok(body)));
        }

        public FakeRpcTransport Fail(RpcStatus status)
        {
            return Then(_ => Task.FromResult(RpcReply.Failed(status, status.ToString())));
        }

        /// <summary>Un appel qui ne répond jamais et ignore son jeton d'annulation.</summary>
        public FakeRpcTransport Hang()
        {
            return Then(_ => new TaskCompletionSource<RpcReply>().Task);
        }

        public FakeRpcTransport Then(Func<CancellationToken, Task<RpcReply>> step)
        {
            _script.Enqueue(step);
            return this;
        }

        public Task<RpcReply> AuthenticateAsync(CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Authentications++;
            }

            return Task.FromResult(AuthReply);
        }

        public Task<RpcReply> CallAsync(string rpcId, string jsonPayload, CancellationToken cancellationToken)
        {
            Func<CancellationToken, Task<RpcReply>> step;
            lock (Calls)
            {
                Calls.Add(rpcId);
                Payloads.Add(jsonPayload);
                step = _script.Count > 0 ? _script.Dequeue() : null;
            }

            return step != null ? step(cancellationToken) : Task.FromResult(Default(rpcId));
        }
    }
}
