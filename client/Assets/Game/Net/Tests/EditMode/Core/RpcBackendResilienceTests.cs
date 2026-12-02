using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.Net.Tests.FakeRpcTransport;

namespace Game.Net.Tests
{
    /// <summary>Délais, nouvelles tentatives, session, version, ordre des appels.</summary>
    public sealed class RpcBackendResilienceTests
    {
        private static readonly string[] Idempotent = { RpcIds.GetProfile, RpcIds.EnterCell, RpcIds.RequestEncounter, RpcIds.CompleteEncounter, RpcIds.GetLeaderboard };

        private FakeRpcTransport _transport;
        private RpcBackend _backend;
        private List<bool> _onlineChanges;

        [SetUp]
        public void SetUp()
        {
            _transport = new FakeRpcTransport();
            _backend = new RpcBackend(_transport, FastOptions());
            _onlineChanges = new List<bool>();
            _backend.OnlineChanged += _onlineChanges.Add;
        }

        [Test]
        public void StartsOfflineUntilTheServerAnswers()
        {
            Assert.IsFalse(_backend.IsOnline);

            _transport.Reply(RpcCodecResponseTests.Profile);
            Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.IsTrue(_backend.IsOnline);
            CollectionAssert.AreEqual(new[] { true }, _onlineChanges);
        }

        [Test]
        public void TimeoutGivesOfflineEvenIfTheTransportIgnoresCancellation()
        {
            _transport.Reply(RpcCodecResponseTests.Profile).Hang().Hang();
            Wait(_backend.GetProfileAsync(CancellationToken.None));
            var watch = Stopwatch.StartNew();

            BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Offline, result.Error);
            StringAssert.Contains("délai", result.Message);
            Assert.Less(watch.ElapsedMilliseconds, 5000);
            Assert.AreEqual(3, _transport.Calls.Count, "un appel réussi, puis une tentative et un rejeu");
            Assert.IsFalse(_backend.IsOnline);
            CollectionAssert.AreEqual(new[] { true, false }, _onlineChanges);
        }

        [Test]
        public void IdempotentCallsAreReplayedAfterANetworkFailure([ValueSource(nameof(Idempotent))] string rpcId)
        {
            _transport.Fail(RpcStatus.Unavailable).Reply(Example(rpcId));

            BackendErrorCode error = RpcBackendContractTests.CallAny(_backend, rpcId);

            Assert.AreEqual(BackendErrorCode.None, error);
            CollectionAssert.AreEqual(new[] { rpcId, rpcId }, _transport.Calls);
            Assert.AreEqual(_transport.Payloads[0], _transport.Payloads[1], "le rejeu envoie la même entrée");
            Assert.IsTrue(_backend.IsOnline);
        }

        [Test]
        public void RetriesAreBounded([ValueSource(nameof(Idempotent))] string rpcId)
        {
            _backend = new RpcBackend(_transport, FastOptions(retries: 2));

            BackendErrorCode error = RpcBackendContractTests.CallAny(_backend, rpcId);

            Assert.AreEqual(BackendErrorCode.Offline, error);
            Assert.AreEqual(3, _transport.Calls.Count);
            Assert.IsFalse(_backend.IsOnline);
        }

        [TestCase(RpcIds.CreateSquad)]
        [TestCase(RpcIds.JoinSquad)]
        public void SquadCallsAreNeverReplayed(string rpcId)
        {
            BackendErrorCode error = RpcBackendContractTests.CallAny(_backend, rpcId);

            Assert.AreEqual(BackendErrorCode.Offline, error);
            Assert.AreEqual(1, _transport.Calls.Count);
        }

        [Test]
        public void ComesBackOnlineAtTheNextAnsweredCall()
        {
            Wait(_backend.GetProfileAsync(CancellationToken.None));
            Assert.IsFalse(_backend.IsOnline);

            _transport.Reply(Error("INVALID_ARGUMENT"));
            Wait(_backend.EnterCellAsync("x", CancellationToken.None));

            Assert.IsTrue(_backend.IsOnline, "une erreur du contrat prouve que le serveur répond");
            CollectionAssert.AreEqual(new[] { true }, _onlineChanges);
        }

        [Test]
        public void TransportExceptionIsANetworkFailure()
        {
            _transport.Then(_ => throw new InvalidOperationException("boum")).Then(_ => Task.FromException<RpcReply>(new TimeoutException("lent")));

            BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Offline, result.Error);
            StringAssert.Contains("TimeoutException", result.Message);
        }

        [Test]
        public void ServerRefusalOutsideTheContractIsUnknownAndNotReplayed()
        {
            _transport.Fail(RpcStatus.Rejected);

            BackendResult<SquadTicket> result = Wait(_backend.CreateSquadAsync(string.Empty, CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Unknown, result.Error);
            Assert.AreEqual(1, _transport.Calls.Count);
            Assert.IsFalse(_backend.IsOnline, "un refus hors contrat ne prouve pas que le module répond");
        }

        [TestCase("")]
        [TestCase("pas du json")]
        [TestCase("[]")]
        [TestCase("{}")]
        [TestCase("{\"api_version\":\"un.zéro\"}")]
        [TestCase("{\"api_version\":\"1.0\",\"user_id\":7}")]
        public void MalformedBodyIsUnknown(string body)
        {
            _transport.Reply(body);

            BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Unknown, result.Error);
            Assert.IsNotEmpty(result.Message);
            Assert.AreEqual(1, _transport.Calls.Count);
            Assert.IsFalse(_backend.IsVersionMismatch);
        }

        [Test]
        public void InputThatJsonCannotCarryNeverReachesTheNetwork()
        {
            BackendResult<Encounter> nan = Wait(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = float.NaN }, CancellationToken.None));
            BackendResult<Encounter> missing = Wait(_backend.RequestEncounterAsync(null, CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.InvalidArgument, nan.Error);
            Assert.AreEqual(BackendErrorCode.InvalidArgument, missing.Error);
            Assert.AreEqual(0, _transport.Calls.Count);
        }

        [Test]
        public void CallerCancellationDoesNotChangeTheOnlineState()
        {
            _transport.Reply(RpcCodecResponseTests.Profile).Hang();
            Wait(_backend.GetProfileAsync(CancellationToken.None));
            using (var cancel = new CancellationTokenSource(30))
            {
                BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(cancel.Token));

                Assert.AreEqual(BackendErrorCode.Offline, result.Error);
                Assert.IsTrue(_backend.IsOnline);
                Assert.AreEqual(2, _transport.Calls.Count, "pas de rejeu après une annulation");
            }
        }

        [Test]
        public void ReauthenticatesOnceThenRedoesTheCall([ValueSource(nameof(Idempotent))] string rpcId)
        {
            _transport.Fail(RpcStatus.Unauthenticated).Reply(Example(rpcId));

            BackendErrorCode error = RpcBackendContractTests.CallAny(_backend, rpcId);

            Assert.AreEqual(BackendErrorCode.None, error);
            Assert.AreEqual(1, _transport.Authentications);
            CollectionAssert.AreEqual(new[] { rpcId, rpcId }, _transport.Calls);
        }

        [Test]
        public void ContractCodeUnauthenticatedAlsoReauthenticates()
        {
            _transport.Reply(Error("UNAUTHENTICATED")).Reply(RpcCodecResponseTests.JoinedSquad);

            BackendResult<SquadTicket> result = Wait(_backend.JoinSquadAsync("opaque", CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, "un 401 n'a rien exécuté : même un RPC non idempotent est refait");
            Assert.AreEqual(1, _transport.Authentications);
        }

        [Test]
        public void StillUnauthenticatedAfterANewSessionIsReturned()
        {
            _transport.Fail(RpcStatus.Unauthenticated).Fail(RpcStatus.Unauthenticated).Reply(RpcCodecResponseTests.Profile);

            BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Unauthenticated, result.Error);
            Assert.AreEqual(1, _transport.Authentications, "une seule ré-authentification par appel");
            Assert.AreEqual(2, _transport.Calls.Count);
        }

        [TestCase(RpcStatus.Unavailable, BackendErrorCode.Offline)]
        [TestCase(RpcStatus.Unauthenticated, BackendErrorCode.Unauthenticated)]
        [TestCase(RpcStatus.Rejected, BackendErrorCode.Unauthenticated)]
        public void FailedReauthenticationEndsTheCall(RpcStatus status, BackendErrorCode expected)
        {
            _transport.AuthReply = RpcReply.Failed(status, "refus");
            _transport.Fail(RpcStatus.Unauthenticated);

            BackendResult<CellInfo> result = Wait(_backend.EnterCellAsync("x", CancellationToken.None));

            Assert.AreEqual(expected, result.Error);
            Assert.AreEqual(1, _transport.Authentications);
            Assert.IsFalse(_backend.IsOnline);
        }

        [Test]
        public void VersionMismatchFromTheServerIsFinal()
        {
            _transport.Reply(RpcCodecResponseTests.Profile).Reply(Error("VERSION_MISMATCH")).Reply(RpcCodecResponseTests.Profile);
            Wait(_backend.GetProfileAsync(CancellationToken.None));

            BackendResult<CellInfo> first = Wait(_backend.EnterCellAsync("x", CancellationToken.None));
            BackendResult<PlayerProfile> second = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.VersionMismatch, first.Error);
            Assert.AreEqual(BackendErrorCode.VersionMismatch, second.Error);
            Assert.AreEqual(2, _transport.Calls.Count, "plus aucun appel une fois la version refusée");
            Assert.IsTrue(_backend.IsVersionMismatch);
            Assert.IsFalse(_backend.IsOnline);
            CollectionAssert.AreEqual(new[] { true, false }, _onlineChanges);
        }

        [TestCase("2.0", true)]
        [TestCase("0.9", true)]
        [TestCase("1.9", false)]
        public void ApiVersionOfEveryOutputIsChecked(string version, bool refused)
        {
            _transport.Reply(RpcCodecResponseTests.Profile.Replace("\"1.0\"", "\"" + version + "\""));

            BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(refused ? BackendErrorCode.VersionMismatch : BackendErrorCode.None, result.Error);
            Assert.AreEqual(refused, _backend.IsVersionMismatch);
            Assert.AreEqual(!refused, _backend.IsOnline);
        }

        [Test]
        public void CallsRunOneAtATimeInTheOrderTheyWereMade()
        {
            var completion = new TaskCompletionSource<RpcReply>();
            _transport.Then(_ => completion.Task).Reply(RpcCodecResponseTests.Encounter);
            _backend = new RpcBackend(_transport, new RpcBackendOptions { CallTimeout = TimeSpan.FromSeconds(10) });

            Task<BackendResult<EncounterReward>> complete = _backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("uuid"), CancellationToken.None);
            Task<BackendResult<Encounter>> request = _backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, CancellationToken.None);
            Thread.Sleep(100);

            CollectionAssert.AreEqual(new[] { RpcIds.CompleteEncounter }, _transport.Calls, "la demande attend la réponse de la complétion");
            Assert.IsFalse(request.IsCompleted);

            completion.SetResult(RpcReply.Ok(RpcCodecResponseTests.Reward));

            Assert.IsTrue(Wait(complete).IsSuccess);
            Assert.IsTrue(Wait(request).IsSuccess);
            CollectionAssert.AreEqual(new[] { RpcIds.CompleteEncounter, RpcIds.RequestEncounter }, _transport.Calls);
        }

        private static string Example(string rpcId)
        {
            switch (rpcId)
            {
                case RpcIds.GetProfile:
                    return RpcCodecResponseTests.Profile;
                case RpcIds.EnterCell:
                    return RpcCodecResponseTests.Cell;
                case RpcIds.RequestEncounter:
                    return RpcCodecResponseTests.Encounter;
                case RpcIds.CompleteEncounter:
                    return RpcCodecResponseTests.Reward;
                default:
                    return RpcCodecResponseTests.Leaderboard;
            }
        }
    }
}
