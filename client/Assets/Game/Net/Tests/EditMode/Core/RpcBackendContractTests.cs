using System;
using System.Threading;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.Net.Tests.FakeRpcTransport;

namespace Game.Net.Tests
{
    /// <summary>Chaque RPC de docs/rpc.md : un cas nominal sur l'exemple exact du contrat, et un cas par
    /// code d'erreur de son tableau.</summary>
    public sealed class RpcBackendContractTests
    {
        private const string V = "{\"api_version\":\"1.0\"";
        private const string CellId = "891f1d48a37ffff";

        private FakeRpcTransport _transport;
        private RpcBackend _backend;

        [SetUp]
        public void SetUp()
        {
            _transport = new FakeRpcTransport();
            _backend = new RpcBackend(_transport, FastOptions());
        }

        [Test]
        public void GetProfile()
        {
            _transport.Reply(RpcCodecResponseTests.Profile);

            BackendResult<PlayerProfile> result = Wait(_backend.GetProfileAsync(CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(3, result.Value.Level);
            Assert.AreEqual(1800L, result.Value.XpNextLevel);
            AssertSent(RpcIds.GetProfile, V + "}");
        }

        [Test]
        public void EnterCell()
        {
            _transport.Reply(RpcCodecResponseTests.Cell);

            BackendResult<CellInfo> result = Wait(_backend.EnterCellAsync(CellId, CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(3, result.Value.ThreatLevel);
            AssertSent(RpcIds.EnterCell, V + ",\"cell\":\"" + CellId + "\"}");
        }

        [Test]
        public void RequestEncounter()
        {
            _transport.Reply(RpcCodecResponseTests.Encounter);
            var request = new EncounterRequest { Cell = CellId, PlayableAreaM2 = 34.5f, DeviceTier = DeviceTier.A };

            BackendResult<Encounter> result = Wait(_backend.RequestEncounterAsync(request, CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(1234567890UL, result.Value.Seed);
            Assert.AreEqual(RobotType.Soldier, result.Value.Robots[0].Type);
            AssertSent(RpcIds.RequestEncounter, V + ",\"cell\":\"" + CellId + "\",\"playable_area_m2\":34.5,\"device_tier\":\"A\"}");
        }

        [Test]
        public void CompleteEncounter()
        {
            _transport.Reply(RpcCodecResponseTests.Reward);

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(Summary("uuid"), CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(55, result.Value.Points);
            Assert.AreEqual(1.4f, result.Value.Multiplier);
            AssertSent(RpcIds.CompleteEncounter, RpcCodec.Encode(Summary("uuid")));
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [Test]
        public void CreateSquad()
        {
            _transport.Reply(RpcCodecResponseTests.CreatedSquad);

            BackendResult<SquadTicket> result = Wait(_backend.CreateSquadAsync(CellId, CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual("opaque", result.Value.JoinToken);
            AssertSent(RpcIds.CreateSquad, V + ",\"cell\":\"" + CellId + "\"}");
        }

        [Test]
        public void JoinSquad()
        {
            _transport.Reply(RpcCodecResponseTests.JoinedSquad);

            BackendResult<SquadTicket> result = Wait(_backend.JoinSquadAsync("opaque", CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual("id.nakama", result.Value.MatchId);
            AssertSent(RpcIds.JoinSquad, V + ",\"join_token\":\"opaque\"}");
        }

        [Test]
        public void GetLeaderboard()
        {
            _transport.Reply(RpcCodecResponseTests.Leaderboard);

            BackendResult<LeaderboardPage> result = Wait(_backend.GetLeaderboardAsync(LeaderboardKind.Weekly, string.Empty, CancellationToken.None));

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(42L, result.Value.Own.Rank);
            AssertSent(RpcIds.GetLeaderboard, V + ",\"kind\":\"WEEKLY\",\"cursor\":\"\"}");
        }

        // Tableau « Erreurs possibles » de docs/rpc.md. UNAUTHENTICATED a ses propres tests
        // (ré-authentification), VERSION_MISMATCH aussi (refus définitif).
        [TestCase(RpcIds.EnterCell, "INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase(RpcIds.RequestEncounter, "INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase(RpcIds.RequestEncounter, "RATE_LIMITED", BackendErrorCode.RateLimited)]
        [TestCase(RpcIds.CompleteEncounter, "INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase(RpcIds.CompleteEncounter, "NOT_FOUND", BackendErrorCode.NotFound)]
        [TestCase(RpcIds.CompleteEncounter, "ALREADY_COMPLETED", BackendErrorCode.AlreadyCompleted)]
        [TestCase(RpcIds.CompleteEncounter, "EXPIRED", BackendErrorCode.Expired)]
        [TestCase(RpcIds.CompleteEncounter, "IMPLAUSIBLE", BackendErrorCode.Implausible)]
        [TestCase(RpcIds.CreateSquad, "INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase(RpcIds.JoinSquad, "INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase(RpcIds.JoinSquad, "NOT_FOUND", BackendErrorCode.NotFound)]
        [TestCase(RpcIds.JoinSquad, "EXPIRED", BackendErrorCode.Expired)]
        [TestCase(RpcIds.JoinSquad, "SQUAD_FULL", BackendErrorCode.SquadFull)]
        [TestCase(RpcIds.GetLeaderboard, "INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase(RpcIds.GetProfile, "SOMETHING_NEW", BackendErrorCode.Unknown)]
        public void ContractErrorIsReturnedAsIs(string rpcId, string code, BackendErrorCode expected)
        {
            _transport.Reply(Error(code));

            BackendErrorCode actual = CallAny(_backend, rpcId);

            Assert.AreEqual(expected, actual);
            Assert.AreEqual(1, _transport.Calls.Count, "une erreur du contrat n'est pas rejouée");
            Assert.AreEqual(rpcId, _transport.Calls[0]);
            Assert.IsTrue(_backend.IsOnline, "le serveur a répondu : en ligne");
            Assert.AreEqual(0, _backend.PendingCompletionCount);
        }

        [Test]
        public void ErrorMessageIsKeptForTheLogs()
        {
            _transport.Reply("{\"error\":{\"code\":\"IMPLAUSIBLE\",\"message\":\"min_duration\"}}");

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(Summary("uuid"), CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Implausible, result.Error);
            StringAssert.Contains("min_duration", result.Message);
        }

        internal static EncounterSummary Summary(string id)
        {
            return new EncounterSummary
            {
                EncounterId = id,
                DurationMs = 48200,
                ShotsFired = 61,
                Kills = new[] { new EncounterKill { RobotId = 1, Weapon = WeaponId.Pistol, WeakPoint = false, AtMs = 12040 } },
                DamageTaken = 38,
                Died = false,
            };
        }

        /// <summary>Appelle le RPC donné avec une entrée valide et rend le code d'erreur obtenu.</summary>
        internal static BackendErrorCode CallAny(IBackend backend, string rpcId)
        {
            CancellationToken none = CancellationToken.None;
            switch (rpcId)
            {
                case RpcIds.GetProfile:
                    return Wait(backend.GetProfileAsync(none)).Error;
                case RpcIds.EnterCell:
                    return Wait(backend.EnterCellAsync(CellId, none)).Error;
                case RpcIds.RequestEncounter:
                    return Wait(backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, none)).Error;
                case RpcIds.CompleteEncounter:
                    return Wait(backend.CompleteEncounterAsync(Summary("uuid"), none)).Error;
                case RpcIds.CreateSquad:
                    return Wait(backend.CreateSquadAsync(CellId, none)).Error;
                case RpcIds.JoinSquad:
                    return Wait(backend.JoinSquadAsync("opaque", none)).Error;
                case RpcIds.GetLeaderboard:
                    return Wait(backend.GetLeaderboardAsync(LeaderboardKind.Weekly, string.Empty, none)).Error;
                default:
                    throw new ArgumentOutOfRangeException(nameof(rpcId), rpcId, "RPC inconnu");
            }
        }

        private void AssertSent(string rpcId, string payload)
        {
            Assert.AreEqual(1, _transport.Calls.Count);
            Assert.AreEqual(rpcId, _transport.Calls[0]);
            Assert.AreEqual(payload, _transport.Payloads[0]);
            Assert.AreEqual(0, _transport.Authentications);
            Assert.IsTrue(_backend.IsOnline);
        }
    }
}
