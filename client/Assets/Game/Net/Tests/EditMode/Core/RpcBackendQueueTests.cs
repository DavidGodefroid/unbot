using System;
using System.Collections.Generic;
using System.Threading;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.Net.Tests.FakeRpcTransport;

namespace Game.Net.Tests
{
    /// <summary>Ce qui garde un résumé en file et ce qui l'en sort.</summary>
    public sealed class RpcBackendQueueTests
    {
        private static readonly TimeSpan Base = TimeSpan.FromSeconds(2);

        private FakeRpcTransport _transport;
        private RpcBackend _backend;
        private List<string> _events;
        private TimeSpan _now;

        [SetUp]
        public void SetUp()
        {
            _transport = new FakeRpcTransport();
            _now = TimeSpan.Zero;
            _backend = new RpcBackend(_transport, new RpcBackendOptions
            {
                CallTimeout = FastOptions().CallTimeout,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
                MaxPendingCompletions = 2,
                ReplayBaseDelay = Base,
                ReplayMaxDelay = TimeSpan.FromSeconds(5),
                Clock = () => _now,
            });
            _events = new List<string>();
            _backend.CompletionSettled += (id, result) => _events.Add("settled=" + id + ":" + (result.IsSuccess ? "points=" + result.Value.Points : result.Error.ToString()));
            _backend.CompletionAbandoned += (id, reason) => _events.Add("abandoned=" + id + ":" + reason);
            _backend.OnlineChanged += online => _events.Add("online=" + online);
        }

        [TestCase(null)]
        [TestCase("<html>502 Bad Gateway</html>")]
        [TestCase("{\"error\":{\"code\":\"TEAPOT\",\"message\":\"m\"}}")]
        public void ReplayAnsweredOutsideTheContractKeepsTheSummary(string body)
        {
            Park("e1");
            _events.Clear();
            Script(body).Reply(RpcCodecResponseTests.Profile);

            BackendResult<PlayerProfile> profile = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.IsTrue(profile.IsSuccess, "une réponse hors contrat au rejeu ne bloque pas l'appel : " + profile.Message);
            Assert.AreEqual(1, _backend.PendingCompletionCount, "le résumé n'est pas réglé : il reste en file");
            Assert.AreEqual(1, _backend.PendingAttemptsOf("e1"));
            CollectionAssert.DoesNotContain(_events, "settled=e1:Unknown");
            CollectionAssert.AreEqual(new[] { "online=True" }, _events);
        }

        [Test]
        public void KeptSummaryIsReplayedAfterAGrowingBoundedDelay()
        {
            Park("e1");
            _transport.Calls.Clear();
            _transport.Default = id => id == RpcIds.CompleteEncounter ? RpcReply.Failed(RpcStatus.Rejected, "HTTP 403") : RpcReply.Ok(RpcCodecResponseTests.Profile);

            // Essai 1 à t = 0 ; délais suivants : 2 s, 4 s, puis 5 s (borne).
            foreach (double at in new[] { 0, 1.9, 2, 5.9, 6, 10.9, 11, 15.9, 16 })
            {
                _now = TimeSpan.FromSeconds(at);
                Wait(_backend.GetProfileAsync(CancellationToken.None));
            }

            Assert.AreEqual(5, _transport.Calls.FindAll(id => id == RpcIds.CompleteEncounter).Count, "rejoué à 0, 2, 6, 11 et 16 s seulement");
            Assert.AreEqual(5, _backend.PendingAttemptsOf("e1"));
            Assert.AreEqual(1, _backend.PendingCompletionCount);

            _transport.Default = id => RpcReply.Ok(id == RpcIds.CompleteEncounter ? RpcCodecResponseTests.Reward : RpcCodecResponseTests.Profile);
            _now = TimeSpan.FromSeconds(21);
            Wait(_backend.GetProfileAsync(CancellationToken.None));

            CollectionAssert.Contains(_events, "settled=e1:points=55");
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [TestCase("EXPIRED", "Expired")]
        [TestCase("NOT_FOUND", "NotFound")]
        [TestCase("IMPLAUSIBLE", "Implausible")]
        [TestCase("INVALID_ARGUMENT", "InvalidArgument")]
        [TestCase("ALREADY_COMPLETED", "AlreadyCompleted")]
        public void ReplayAnsweredByTheContractRemovesTheSummary(string code, string announced)
        {
            Park("e1");
            _transport.Reply(Error(code)).Reply(RpcCodecResponseTests.Profile);

            Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(0, _backend.PendingCompletionCount);
            CollectionAssert.Contains(_events, "settled=e1:" + announced);
        }

        [TestCase(null)]
        [TestCase("pas du json")]
        public void CompletionAnsweredOutsideTheContractIsQueuedNotLost(string body)
        {
            Script(body);

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("e1"), CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Unknown, result.Error);
            Assert.AreEqual(1, _backend.PendingCompletionCount);
            Assert.AreEqual(1, _backend.PendingAttemptsOf("e1"), "le rejeu attend le délai, il ne suit pas aussitôt");
        }

        [Test]
        public void FullQueueAbandonsTheOldestWithItsOwnEvent()
        {
            Park("a");
            Park("b");
            Park("c");

            Assert.AreEqual(2, _backend.PendingCompletionCount);
            CollectionAssert.AreEqual(new[] { "abandoned=a:QueueFull" }, _events, "un motif propre, pas un Expired du serveur");
        }

        /// <summary>Met un résumé en file : le réseau manque au moment de l'envoyer.</summary>
        private void Park(string encounterId)
        {
            BackendResult<EncounterReward> lost = Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary(encounterId), CancellationToken.None));
            Assert.AreEqual(BackendErrorCode.Offline, lost.Error);
        }

        /// <summary>Une réponse hors contrat : refus d'un intermédiaire (<c>null</c>) ou corps HTTP 200 donné.</summary>
        private FakeRpcTransport Script(string body)
        {
            return body == null ? _transport.Fail(RpcStatus.Rejected) : _transport.Reply(body);
        }
    }
}
