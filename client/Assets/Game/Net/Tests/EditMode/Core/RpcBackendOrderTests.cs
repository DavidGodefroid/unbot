using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.Net.Tests.FakeRpcTransport;

namespace Game.Net.Tests
{
    /// <summary>Annulation, ADR 0005 côté client, et événements levés hors verrou.</summary>
    public sealed class RpcBackendOrderTests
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

        [TestCase(RpcStatus.Rejected)]
        [TestCase(RpcStatus.Unauthenticated)]
        public void RefusedReauthenticationQueuesTheSummaryAndGoesOffline(RpcStatus refusal)
        {
            _transport.Reply(RpcCodecResponseTests.Profile);
            Wait(_backend.GetProfileAsync(CancellationToken.None));
            Assert.IsTrue(_backend.IsOnline);
            _transport.AuthReply = RpcReply.Failed(refusal, "compte refusé");
            _transport.Default = id => RpcReply.Failed(RpcStatus.Unauthenticated, "HTTP 401");

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("e1"), CancellationToken.None));
            BackendResult<PlayerProfile> next = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Unauthenticated, result.Error);
            Assert.AreEqual(BackendErrorCode.Unauthenticated, next.Error);
            Assert.AreEqual(1, _backend.PendingCompletionCount, "le résumé n'est pas perdu");
            Assert.IsFalse(_backend.IsOnline, "hors ligne tant que l'authentification échoue");
            CollectionAssert.AreEqual(new[] { "online=True", "online=False" }, _events);

            _transport.AuthReply = RpcReply.Ok("{}");
            _transport.Fail(RpcStatus.Unauthenticated).Reply(RpcCodecResponseTests.Reward).Reply(RpcCodecResponseTests.Profile);
            Assert.IsTrue(Wait(_backend.GetProfileAsync(CancellationToken.None)).IsSuccess);

            CollectionAssert.AreEqual(new[] { "online=True", "online=False", "online=True", "settled=e1:points=55" }, _events);
        }

        [Test]
        public void AlreadyCancelledTokenNeverReachesTheTransport()
        {
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                _transport.Default = id => RpcReply.Failed(RpcStatus.Unauthenticated, "HTTP 401");

                BackendResult<PlayerProfile> profile = Wait(_backend.GetProfileAsync(cancel.Token));
                BackendResult<EncounterReward> reward = Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("e1"), cancel.Token));

                Assert.AreEqual(BackendErrorCode.Offline, profile.Error);
                Assert.AreEqual(BackendErrorCode.Offline, reward.Error);
                Assert.AreEqual(0, _transport.Calls.Count, "aucun RPC");
                Assert.AreEqual(0, _transport.Authentications, "aucune authentification");
                Assert.AreEqual(1, _backend.PendingCompletionCount, "le résumé annulé avant l'envoi est gardé");
                CollectionAssert.IsEmpty(_events);
            }
        }

        [TestCase(false, "settled=uuid:points=55")]
        [TestCase(true, "settled=uuid:AlreadyCompleted")]
        public void RedeliveredEncounterIsSettledFirstThenRequestedAgain(bool alreadyCompleted, string announced)
        {
            // Le résumé de « uuid » attend son délai de rejeu : la demande part donc sans lui, et le
            // serveur, qui n'a rien reçu, redélivre « uuid » (ADR 0005, point 3).
            _transport.Fail(RpcStatus.Rejected);
            Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("uuid"), CancellationToken.None));
            _transport.Calls.Clear();
            _transport.Reply(RpcCodecResponseTests.Encounter)
                .Reply(alreadyCompleted ? Error("ALREADY_COMPLETED") : RpcCodecResponseTests.Reward)
                .Reply(RpcCodecResponseTests.Encounter.Replace("\"uuid\"", "\"suivante\""));

            BackendResult<Encounter> result = Wait(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual("suivante", result.Value.EncounterId, "la rencontre déjà jouée n'est pas rendue une seconde fois");
            CollectionAssert.AreEqual(new[] { RpcIds.RequestEncounter, RpcIds.CompleteEncounter, RpcIds.RequestEncounter }, _transport.Calls);
            CollectionAssert.Contains(_events, announced);
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void StreakEndedIsSentAsIsIncludingWhenTheRequestIsSentAgainAfterARedelivery(bool streakEnded)
        {
            // ADR 0006 : le champ part tel quel ; après une redélivrance (ADR 0005), la demande renvoyée le porte encore.
            _transport.Fail(RpcStatus.Rejected);
            Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("uuid"), CancellationToken.None));
            _transport.Calls.Clear();
            _transport.Payloads.Clear();
            _transport.Reply(RpcCodecResponseTests.Encounter)
                .Reply(RpcCodecResponseTests.Reward)
                .Reply(RpcCodecResponseTests.Encounter.Replace("\"uuid\"", "\"suivante\""));
            var request = new EncounterRequest { Cell = "891f1d48a37ffff", PlayableAreaM2 = 34.5f, DeviceTier = DeviceTier.A, StreakEnded = streakEnded };

            BackendResult<Encounter> result = Wait(_backend.RequestEncounterAsync(request, CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            CollectionAssert.AreEqual(new[] { RpcIds.RequestEncounter, RpcIds.CompleteEncounter, RpcIds.RequestEncounter }, _transport.Calls);
            string expected = RpcCodec.Encode(request);
            Assert.AreEqual(expected, _transport.Payloads[0]);
            Assert.AreEqual(expected, _transport.Payloads[2], "la demande renvoyée est la même");
            Assert.AreEqual(streakEnded, _transport.Payloads[2].Contains("\"streak_ended\":true"));
        }

        [TestCase(RpcStatus.Unavailable, BackendErrorCode.Offline)]
        [TestCase(RpcStatus.Rejected, BackendErrorCode.Unknown)]
        public void RedeliveredEncounterIsWithheldWhileItsSummaryCannotBeSettled(RpcStatus replay, BackendErrorCode expected)
        {
            _transport.Fail(RpcStatus.Rejected);
            Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary("uuid"), CancellationToken.None));
            _transport.Calls.Clear();
            _transport.Reply(RpcCodecResponseTests.Encounter).Fail(replay).Reply(RpcCodecResponseTests.Encounter);

            BackendResult<Encounter> result = Wait(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, CancellationToken.None));

            Assert.AreEqual(expected, result.Error);
            Assert.IsNull(result.Value);
            CollectionAssert.AreEqual(new[] { RpcIds.RequestEncounter, RpcIds.CompleteEncounter }, _transport.Calls, "pas de seconde demande tant que le résumé n'est pas réglé");
            Assert.AreEqual(1, _backend.PendingCompletionCount);
        }

        [Test]
        public void EventsAreRaisedOutsideTheLockEvenWithASynchronousTransport()
        {
            // Le transport simulé répond de façon synchrone. Chaque gestionnaire rappelle le backend
            // depuis un autre thread et attend que l'appel soit pris : sous verrou, il n'y arriverait pas.
            var entered = new List<string>();
            Action<string> reenter = name =>
            {
                Task call = Task.Run(() => { _ = _backend.GetProfileAsync(CancellationToken.None); });
                lock (entered)
                {
                    entered.Add(name + "=" + call.Wait(TimeSpan.FromSeconds(2)));
                }
            };
            _backend.OnlineChanged += online => reenter("online");
            _backend.CompletionSettled += (id, result) => reenter("settled");
            _backend.CompletionAbandoned += (id, reason) => reenter("abandoned");
            _transport.Default = id => RpcReply.Failed(RpcStatus.Unavailable, "pas de réseau");

            Park("a");
            Park("b");
            Park("c");
            _transport.Default = id => RpcReply.Ok(id == RpcIds.CompleteEncounter ? RpcCodecResponseTests.Reward : RpcCodecResponseTests.Profile);
            Wait(_backend.GetProfileAsync(CancellationToken.None));
            _transport.Default = id => RpcReply.Failed(RpcStatus.Unavailable, "pas de réseau");
            Wait(_backend.GetProfileAsync(CancellationToken.None));

            lock (entered)
            {
                CollectionAssert.DoesNotContain(entered, "online=False");
                CollectionAssert.DoesNotContain(entered, "settled=False");
                CollectionAssert.DoesNotContain(entered, "abandoned=False");
                CollectionAssert.IsSubsetOf(new[] { "online=True", "settled=True", "abandoned=True" }, entered);
            }
        }

        /// <summary>Met un résumé en file : le réseau manque au moment de l'envoyer.</summary>
        private void Park(string encounterId)
        {
            BackendResult<EncounterReward> lost = Wait(_backend.CompleteEncounterAsync(RpcBackendContractTests.Summary(encounterId), CancellationToken.None));
            Assert.AreEqual(BackendErrorCode.Offline, lost.Error);
        }
    }
}
