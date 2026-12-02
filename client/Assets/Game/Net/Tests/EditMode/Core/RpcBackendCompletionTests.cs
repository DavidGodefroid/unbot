using System.Collections.Generic;
using System.Threading;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.Net.Tests.FakeRpcTransport;

namespace Game.Net.Tests
{
    /// <summary>Rejeu des complétions et file des résumés en attente de réseau.</summary>
    public sealed class RpcBackendCompletionTests
    {
        private FakeRpcTransport _transport;
        private RpcBackend _backend;
        private List<string> _settled;

        [SetUp]
        public void SetUp()
        {
            _transport = new FakeRpcTransport();
            _backend = new RpcBackend(_transport, new RpcBackendOptions { CallTimeout = FastOptions().CallTimeout, MaxRetries = 1, RetryDelay = FastOptions().RetryDelay, MaxPendingCompletions = 2 });
            _settled = new List<string>();
            _backend.CompletionSettled += (id, result) => _settled.Add(id + ":" + (result.IsSuccess ? "points=" + result.Value.Points : result.Error + "/" + result.Message));
        }

        [Test]
        public void ReplayThatReturnsTheOriginalOutputIsASuccess()
        {
            // La première réponse s'est perdue ; le serveur rend la même sortie au rejeu.
            _transport.Hang().Reply(RpcCodecResponseTests.Reward);

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(55, result.Value.Points);
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [Test]
        public void ReplayAnsweredAlreadyCompletedIsSettledWithoutReward()
        {
            _transport.Hang().Reply(Error("ALREADY_COMPLETED"));

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.AlreadyCompleted, result.Error);
            Assert.AreEqual(RpcBackend.SettledWithoutReward, result.Message);
            Assert.AreEqual(0, _backend.PendingCompletionCount, "réglée côté serveur : rien à rejouer");
            Assert.IsTrue(_backend.IsOnline);
        }

        [Test]
        public void AlreadyCompletedAtTheFirstAttemptIsAPlainError()
        {
            _transport.Reply(Error("ALREADY_COMPLETED"));

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.AlreadyCompleted, result.Error);
            Assert.AreNotEqual(RpcBackend.SettledWithoutReward, result.Message);
        }

        [Test]
        public void SummaryIsKeptWhenTheNetworkIsDownThenReplayedBeforeTheNextCall()
        {
            BackendResult<EncounterReward> lost = Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Offline, lost.Error);
            Assert.AreEqual(1, _backend.PendingCompletionCount);
            Assert.IsFalse(_backend.IsOnline);
            CollectionAssert.IsEmpty(_settled);

            _transport.Calls.Clear();
            _transport.Payloads.Clear();
            _transport.Reply(RpcCodecResponseTests.Reward).Reply(RpcCodecResponseTests.Encounter);
            BackendResult<Encounter> next = Wait(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, CancellationToken.None));

            Assert.IsTrue(next.IsSuccess, next.Message);
            CollectionAssert.AreEqual(new[] { RpcIds.CompleteEncounter, RpcIds.RequestEncounter }, _transport.Calls, "la rencontre est complétée avant de demander la suivante");
            Assert.AreEqual(RpcCodec.Encode(Summary("a")), _transport.Payloads[0]);
            CollectionAssert.AreEqual(new[] { "a:points=55" }, _settled);
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [Test]
        public void NextCallIsNotSentWhileASummaryCannotBeDelivered()
        {
            Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));
            _transport.Calls.Clear();

            BackendResult<Encounter> next = Wait(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Offline, next.Error);
            CollectionAssert.DoesNotContain(_transport.Calls, RpcIds.RequestEncounter);
            Assert.AreEqual(1, _backend.PendingCompletionCount);
        }

        [Test]
        public void SummariesAreReplayedInOrderAndANewOneWaitsBehindThem()
        {
            Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));
            Wait(_backend.CompleteEncounterAsync(Summary("b"), CancellationToken.None));
            Assert.AreEqual(2, _backend.PendingCompletionCount);
            _transport.Calls.Clear();
            _transport.Payloads.Clear();
            _transport.Default = id => RpcReply.Ok(id == RpcIds.CompleteEncounter ? RpcCodecResponseTests.Reward : RpcCodecResponseTests.Profile);

            BackendResult<EncounterReward> third = Wait(_backend.CompleteEncounterAsync(Summary("c"), CancellationToken.None));

            Assert.IsTrue(third.IsSuccess, third.Message);
            CollectionAssert.AreEqual(new[] { RpcCodec.Encode(Summary("a")), RpcCodec.Encode(Summary("b")), RpcCodec.Encode(Summary("c")) }, _transport.Payloads);
            CollectionAssert.AreEqual(new[] { "a:points=55", "b:points=55" }, _settled, "la troisième est rendue à son appelant, pas annoncée");
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [Test]
        public void ReplayedSummaryRefusedByTheContractIsDroppedAndAnnounced()
        {
            Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));
            Wait(_backend.CompleteEncounterAsync(Summary("b"), CancellationToken.None));
            _transport.Reply(Error("EXPIRED")).Reply(Error("ALREADY_COMPLETED")).Reply(RpcCodecResponseTests.Profile);

            BackendResult<PlayerProfile> profile = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.IsTrue(profile.IsSuccess, profile.Message);
            Assert.AreEqual(0, _backend.PendingCompletionCount);
            Assert.AreEqual(2, _settled.Count);
            StringAssert.StartsWith("a:Expired/", _settled[0]);
            Assert.AreEqual("b:AlreadyCompleted/" + RpcBackend.SettledWithoutReward, _settled[1]);
        }

        [Test]
        public void QueueIsBoundedAndDropsTheOldest()
        {
            Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));
            Wait(_backend.CompleteEncounterAsync(Summary("b"), CancellationToken.None));
            Wait(_backend.CompleteEncounterAsync(Summary("c"), CancellationToken.None));

            Assert.AreEqual(2, _backend.PendingCompletionCount);
            CollectionAssert.IsEmpty(_settled, "un abandon n'est pas une réponse du serveur : voir CompletionAbandoned (RpcBackendQueueTests)");
        }

        [Test]
        public void ContractErrorsAreNeverQueued()
        {
            _transport.Reply(Error("IMPLAUSIBLE"));

            Wait(_backend.CompleteEncounterAsync(Summary("a"), CancellationToken.None));

            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [Test]
        public void OfflineBackendNeverCallsAnything()
        {
            var offline = new OfflineBackend();

            Assert.IsFalse(offline.IsOnline);
            foreach (string rpcId in new[] { RpcIds.GetProfile, RpcIds.EnterCell, RpcIds.RequestEncounter, RpcIds.CompleteEncounter, RpcIds.CreateSquad, RpcIds.JoinSquad, RpcIds.GetLeaderboard })
            {
                Assert.AreEqual(BackendErrorCode.Offline, RpcBackendContractTests.CallAny(offline, rpcId), rpcId);
            }
        }

        private static EncounterSummary Summary(string id)
        {
            return RpcBackendContractTests.Summary(id);
        }
    }
}
