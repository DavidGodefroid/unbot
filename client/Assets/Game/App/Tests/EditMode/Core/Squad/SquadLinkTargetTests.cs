using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Presentation;
using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Un lien profond jusqu'à l'écran Escouade : entrée, resynchronisation, refus expliqués.</summary>
    public sealed class SquadLinkTargetTests
    {
        private const string Match = "0f8fad5b-d9cb-469f-a165-70867728950e.unbot1";

        [Test]
        public void A_join_link_spends_its_token_through_the_squad_screen_after_consent_only()
        {
            var backend = new Backend();
            var entry = new Entry();
            var screen = new SquadScreen(backend, entry);
            var target = new SquadLinkTarget(screen);
            var router = new SquadLinkRouter(new SquadLinkRouterTests.FakeDecoder());
            Assert.IsTrue(target.Offer(router, SquadLinkRouterTests.JoinUrl("tok")));
            Assert.AreEqual(SquadLinkOutcome.Pending, router.Update(false, target));
            Assert.IsEmpty(backend.Calls, "aucun appel avant le consentement (ADR 0009)");

            Assert.IsTrue(target.Show(router.Update(true, target), router.LastStatus));
            CollectionAssert.AreEqual(new[] { "join tok" }, backend.Calls);
            Assert.AreEqual(SquadPhase.Aligning, screen.Phase);
            Assert.AreEqual(Match, target.CurrentMatchId);
            Assert.IsTrue(target.IsConnectedMember);

            router.Offer(SquadLinkRouterTests.ResyncUrl());
            Assert.AreEqual(SquadLinkOutcome.Resynced, router.Update(true, target));
            Assert.AreEqual(1, backend.Calls.Count, "resynchroniser n'appelle aucun RPC");
        }

        [Test]
        public void Refused_links_leave_their_reason_on_the_screen()
        {
            var screen = new SquadScreen(new Backend(), new Entry());
            var target = new SquadLinkTarget(screen);
            var router = new SquadLinkRouter(new SquadLinkRouterTests.FakeDecoder());
            Assert.IsTrue(target.Offer(router, "unbot://squad/1/oops"));
            Assert.AreEqual(TextKey.SquadLinkInvalid, screen.MessageKey);
            Assert.IsTrue(target.Offer(router, "unbot://squad/9/" + Match + "/tok"));
            Assert.AreEqual(TextKey.SquadLinkOutdated, screen.MessageKey);
            Assert.IsFalse(target.Offer(router, "https://example.org/"), "un lien étranger n'ouvre rien");

            target.Offer(router, SquadLinkRouterTests.ResyncUrl());
            Assert.IsTrue(target.Show(router.Update(true, target), router.LastStatus));
            Assert.AreEqual(TextKey.SquadResyncRefused, screen.MessageKey, "hors escouade");
            Assert.IsFalse(target.Show(SquadLinkOutcome.None, SquadLinkStatus.Valid));
        }

        [Test]
        public void The_squad_screen_stays_open_in_combat_while_a_squad_is_in_progress()
        {
            (AppFlow flow, AppRuntime runtime) = AppScreensRig();
            var screens = new AppScreens(runtime);
            flow.Start(cameraAlreadyGranted: false);
            flow.AcceptWarning(cameraAlreadyGranted: false);
            flow.ConfirmCameraExplanation();
            flow.OnCameraPermission(true);
            runtime.Update();
            Assert.IsNotNull(runtime.Session);
            Assert.IsFalse(screens.Open(ScreenId.Squad), "en combat, sans escouade : par la pause seulement");
            bool inProgress = true;
            screens.SquadInProgress = () => inProgress;
            Assert.IsTrue(screens.Open(ScreenId.Squad));
            Assert.IsFalse(screens.Allowed(ScreenId.Profile), "les autres menus restent à la pause");
            inProgress = false;
            screens.Update();
            Assert.AreEqual(ScreenId.None, screens.Current, "l'escouade quittée, l'écran se ferme en combat");
        }

        private static (AppFlow, AppRuntime) AppScreensRig()
        {
            var room = Game.Core.Testing.FakeWorldGeometry.LivingRoom();
            room.DetectedFloorArea = 20f;
            var pose = new Game.Core.Testing.FakePlayerPose(room.PlayerPosition);
            room.Follow(pose);
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "1.0.0");
            var backend = new Game.Core.Testing.FakeBackend(SessionRig.Balance, 3);
            var runtime = new AppRuntime(flow, () => new SessionRig.FakeArWorld(room, pose), () => backend,
                (consent, world, b) => new GameSession(consent, SessionRig.Balance, world, b, 1UL));
            return (flow, runtime);
        }
    

        /// <summary>RPC d'escouade répondus tout de suite : <c>rpc_join_squad</c> rend le match.</summary>
        private sealed class Backend : IBackend
        {
            public List<string> Calls { get; } = new List<string>();

            public bool IsOnline => true;

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Reply("create " + cell);

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Reply("join " + joinToken);

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => throw new NotSupportedException();

            private Task<BackendResult<SquadTicket>> Reply(string call)
            {
                Calls.Add(call);
                return Task.FromResult(BackendResult<SquadTicket>.Success(new SquadTicket { MatchId = Match }));
            }
        }

        private sealed class Entry : ISquadMatchEntry
        {
            public Task<bool> EnterAsync(string matchId, bool creator, CancellationToken cancellationToken) => Task.FromResult(true);

            public Task LeaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }
}
