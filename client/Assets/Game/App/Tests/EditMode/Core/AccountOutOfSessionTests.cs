using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Compte hors session (ADR 0009 point 2) et suppression qui attend le joueur.</summary>
    public sealed class AccountOutOfSessionTests
    {
        private sealed class ServerAccount : IAccountService
        {
            public List<string> Calls { get; } = new List<string>();

            public Task<AccountOutcome> LinkAsync(AccountProvider provider, CancellationToken cancellationToken) => Done("link");

            public Task<AccountOutcome> DeleteAsync(CancellationToken cancellationToken) => Done("delete");

            public Task<(AccountOutcome Outcome, string Location, string Content)> ExportAsync(CancellationToken cancellationToken)
            {
                Calls.Add("export");
                return Task.FromResult((AccountOutcome.Done, "export", "{}"));
            }

            private Task<AccountOutcome> Done(string call)
            {
                Calls.Add(call);
                return Task.FromResult(AccountOutcome.Done);
            }
        }

        [Test]
        public void Account_operations_connect_only_once_the_warning_is_accepted_and_only_when_asked()
        {
            var store = new AppFlowTests.MemoryStore();
            var flow = new AppFlow(store, "1.0.0");
            var server = new ServerAccount();
            int connections = 0;
            var service = new DeferredAccountService(() => flow.WarningAccepted, () =>
            {
                connections++;
                return server;
            });
            var screen = new AccountScreen(service);

            flow.Start(cameraAlreadyGranted: false);
            screen.ExportAsync(default).Wait();
            Assert.AreEqual(TextKey.AccountConsentRequired, screen.MessageKey);
            screen.ArmDeletion();
            screen.ConfirmDeletionAsync(default).Wait();
            screen.LinkAsync(AccountProvider.Apple, default).Wait();
            Assert.AreEqual(0, connections, "avant l'avertissement : aucune connexion");
            Assert.IsFalse(service.Connected);
            Assert.IsFalse(screen.IsDeleted);

            flow.AcceptWarning(cameraAlreadyGranted: false);
            Assert.AreEqual(0, connections, "afficher le compte ne connecte rien");
            screen.ExportAsync(default).Wait();
            Assert.AreEqual(TextKey.AccountExported, screen.MessageKey);
            screen.ExportAsync(default).Wait();
            Assert.AreEqual(1, connections, "une connexion, à la première opération, gardée ensuite");
            CollectionAssert.AreEqual(new[] { "export", "export" }, server.Calls);
        }

        [Test]
        public void After_the_deletion_nothing_restarts_until_the_player_asks()
        {
            var backend = new DisposableBackend();
            int worlds = 0, backends = 0;
            var room = FakeWorldGeometry.LivingRoom();
            room.DetectedFloorArea = 20f;
            var pose = new FakePlayerPose(room.PlayerPosition);
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "1.0.0");
            var runtime = new AppRuntime(
                flow,
                () =>
                {
                    worlds++;
                    return new SessionRig.FakeArWorld(room, pose);
                },
                () =>
                {
                    backends++;
                    return backend;
                },
                (consent, world, b) => new GameSession(consent, SessionRig.Balance, world, b, 1UL));
            var screens = new AppScreens(runtime);
            flow.Start(cameraAlreadyGranted: true);
            flow.AcceptWarning(cameraAlreadyGranted: true);
            GameSession session = runtime.Update(0f);
            session.TogglePause();
            session.Tick(0.1, default, SessionRig.Portrait);
            Assert.IsTrue(screens.Open(ScreenId.Settings) && screens.Open(ScreenId.Account) && screens.Open(ScreenId.DeleteAccount));

            var account = new AccountScreen(new ServerAccount());
            account.Deleted += runtime.StopAfterDeletion;
            account.ArmDeletion();
            account.ConfirmDeletionAsync(default).Wait();
            Assert.IsTrue(account.IsDeleted);
            Assert.IsTrue(runtime.AccountDeleted);
            Assert.IsTrue(backend.Disposed, "transport et session du serveur libérés");
            Assert.IsNull(runtime.Session);
            Assert.IsNull(runtime.Backend);

            screens.Back();
            screens.Back();
            screens.Back();
            for (int frame = 0; frame < 20; frame++)
            {
                Assert.IsNull(runtime.Update(1f), "aucune session, donc aucun compte recréé");
                screens.Update();
            }

            Assert.AreEqual(ScreenId.DeleteAccount, screens.Current, "l'écran de suppression attend « Recommencer »");
            Assert.IsFalse(runtime.WaitingForWorld || runtime.ShowsConnection);
            Assert.AreEqual((1, 1), (worlds, backends), "rien n'est recréé");
            account.ExportAsync(default).Wait();
            Assert.AreEqual(TextKey.AccountDeleted, account.MessageKey, "plus aucune opération après la suppression");
        }

        private sealed class DisposableBackend : IBackend, IDisposable
        {
            private readonly FakeBackend _inner = new FakeBackend(SessionRig.Balance, 5);

            public bool Disposed { get; private set; }

            public bool IsOnline => _inner.IsOnline;

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken c) => _inner.GetProfileAsync(c);

            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken c) => _inner.EnterCellAsync(cell, c);

            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken c) => _inner.RequestEncounterAsync(request, c);

            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken c) => _inner.CompleteEncounterAsync(summary, c);

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken c) => _inner.CreateSquadAsync(cell, c);

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken c) => _inner.JoinSquadAsync(joinToken, c);

            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken c) => _inner.GetLeaderboardAsync(kind, cursor, c);

            public void Dispose() => Disposed = true;
        }
    }
}
