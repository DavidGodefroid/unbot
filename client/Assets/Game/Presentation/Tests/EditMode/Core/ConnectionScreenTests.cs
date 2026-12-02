using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class ConnectionScreenTests
    {
        /// <summary>Profils répondus à la main, un par demande.</summary>
        private sealed class ProfileBackend : IBackend
        {
            public List<TaskCompletionSource<BackendResult<PlayerProfile>>> Calls { get; } = new List<TaskCompletionSource<BackendResult<PlayerProfile>>>();

            public bool IsOnline => true;

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken)
            {
                var reply = new TaskCompletionSource<BackendResult<PlayerProfile>>();
                Calls.Add(reply);
                return reply.Task;
            }

            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        }

        private static readonly PlayerProfile Profile = new PlayerProfile { Level = 4, Xp = 2000 };

        [Test]
        public void The_profile_answer_resolves_the_connection_online()
        {
            var backend = new ProfileBackend();
            var screen = new ConnectionScreen(new PresentationSettings());
            Task connect = screen.StartAsync(backend, default);
            Assert.AreEqual(ConnectionState.Connecting, screen.State);
            Assert.AreEqual(TextKey.BootConnecting, screen.MessageKey);
            Assert.IsFalse(screen.IsResolved);
            Assert.IsFalse(screen.ShowsChoices);
            screen.Tick(4.9f);
            Assert.AreEqual(ConnectionState.Connecting, screen.State);
            backend.Calls[0].SetResult(BackendResult<PlayerProfile>.Success(Profile));
            connect.Wait();
            Assert.AreEqual(ConnectionState.Online, screen.State);
            Assert.AreSame(Profile, screen.Profile);
            Assert.IsTrue(screen.IsResolved);
        }

        [Test]
        public void Without_an_answer_after_five_seconds_offline_play_is_offered_and_can_be_chosen()
        {
            var backend = new ProfileBackend();
            var screen = new ConnectionScreen(new PresentationSettings());
            Task connect = screen.StartAsync(backend, default);
            screen.Tick(2.5f);
            screen.Tick(2.5f);
            Assert.AreEqual(ConnectionState.OfflineOffer, screen.State);
            Assert.AreEqual(TextKey.BootServerUnreachable, screen.MessageKey);
            Assert.IsTrue(screen.ShowsChoices && screen.ShowsRetry);
            Assert.IsFalse(screen.ShowsUpdate);
            Assert.IsFalse(screen.IsResolved, "le joueur choisit");

            screen.ChooseOffline();
            Assert.AreEqual(ConnectionState.OfflineChosen, screen.State);
            Assert.IsTrue(screen.IsResolved);
            backend.Calls[0].SetResult(BackendResult<PlayerProfile>.Success(Profile));
            connect.Wait();
            Assert.AreEqual(ConnectionState.OfflineChosen, screen.State, "une réponse tardive ne revient pas sur le choix");
            screen.ChooseOffline();
            Assert.IsNull(screen.Profile);
        }

        [Test]
        public void An_offline_answer_offers_offline_play_at_once_and_retry_reconnects()
        {
            var backend = new ProfileBackend();
            var screen = new ConnectionScreen(new PresentationSettings());
            Assert.IsTrue(screen.RetryAsync(default).IsCompleted, "rien à réessayer avant le début");
            Task first = screen.StartAsync(backend, default);
            backend.Calls[0].SetResult(BackendResult<PlayerProfile>.Failure(BackendErrorCode.Offline));
            first.Wait();
            Assert.AreEqual(ConnectionState.OfflineOffer, screen.State);

            Task retry = screen.RetryAsync(default);
            Assert.AreEqual(2, backend.Calls.Count);
            Assert.AreEqual(ConnectionState.Connecting, screen.State);
            screen.Tick(4f);
            Assert.AreEqual(ConnectionState.Connecting, screen.State, "le délai repart de zéro");
            Assert.IsTrue(screen.RetryAsync(default).IsCompleted);
            Assert.AreEqual(2, backend.Calls.Count, "pas de nouvel essai pendant une connexion");
            backend.Calls[1].SetResult(BackendResult<PlayerProfile>.Success(Profile));
            retry.Wait();
            Assert.AreEqual(ConnectionState.Online, screen.State);
        }

        [Test]
        public void A_version_mismatch_asks_for_the_update_and_still_allows_offline_play()
        {
            var backend = new ProfileBackend();
            var screen = new ConnectionScreen(new PresentationSettings());
            Task connect = screen.StartAsync(backend, default);
            backend.Calls[0].SetResult(BackendResult<PlayerProfile>.Failure(BackendErrorCode.VersionMismatch));
            connect.Wait();
            Assert.AreEqual(ConnectionState.UpdateRequired, screen.State);
            Assert.AreEqual(TextKey.BootUpdateRequired, screen.MessageKey);
            Assert.IsTrue(screen.ShowsUpdate, "lien vers le store");
            Assert.IsFalse(screen.ShowsRetry, "réessayer ne change pas la version");
            Assert.IsTrue(screen.RetryAsync(default).IsCompleted);
            Assert.AreEqual(1, backend.Calls.Count, "aucun nouvel appel");
            screen.Tick(10f);
            Assert.AreEqual(ConnectionState.UpdateRequired, screen.State);
            Assert.AreEqual(StoreLinks.AppStore, StoreLinks.For(iOS: true));
            Assert.AreEqual(StoreLinks.GooglePlay, StoreLinks.For(iOS: false));
            screen.ChooseOffline();
            Assert.IsTrue(screen.IsResolved);
        }

        [Test]
        public void A_failing_backend_counts_as_no_network()
        {
            var screen = new ConnectionScreen(new PresentationSettings());
            var backend = new ProfileBackend();
            Task connect = screen.StartAsync(backend, default);
            backend.Calls[0].SetException(new InvalidOperationException("panne"));
            connect.Wait();
            Assert.AreEqual(ConnectionState.OfflineOffer, screen.State);
        }
    }
}
