using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class OnlineScreensTests
    {
        /// <summary>Classements répondus à la main, dans l'ordre des demandes.</summary>
        private sealed class LeaderboardBackend : IBackend
        {
            public List<(LeaderboardKind Kind, string Cursor, TaskCompletionSource<BackendResult<LeaderboardPage>> Reply)> Calls { get; } =
                new List<(LeaderboardKind, string, TaskCompletionSource<BackendResult<LeaderboardPage>>)>();

            public bool IsOnline => true;

            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken)
            {
                var reply = new TaskCompletionSource<BackendResult<LeaderboardPage>>();
                Calls.Add((kind, cursor, reply));
                return reply.Task;
            }

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("panne");
            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => throw new NotSupportedException();
        }

        private static SimRig Rig(long xp, FakeBackendMode mode = FakeBackendMode.Online)
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            return new SimRig(room, mode, new GameSimulationOptions { TotalXp = xp });
        }

        private static LeaderboardPage Page(int first, int count, string next, long? own = null)
        {
            return new LeaderboardPage
            {
                Entries = Enumerable.Range(first, count).Select(rank => new LeaderboardEntry { Rank = rank, DisplayName = "p" + rank, Score = 1000 - rank }).ToArray(),
                Own = own.HasValue ? new LeaderboardEntry { Rank = own.Value, DisplayName = "moi", Score = 5 } : null,
                NextCursor = next,
            };
        }

        [Test]
        public void The_profile_shows_the_server_level_progress_weapons_and_records()
        {
            long xp = SimRig.Balance.Progression.XpPerLevelFactor * 3 + 450; // niveau 3 commencé à 900, suivant à 1800
            SimRig rig = Rig(xp);
            var screen = new ProfileScreen(rig.Config);
            Task load = screen.LoadAsync(rig.Backend, rig.Sim, default);
            Assert.IsTrue(load.IsCompleted);
            Assert.AreEqual(LoadState.Ready, screen.State);
            Assert.AreEqual(3, screen.Level);
            Assert.AreEqual(1350, screen.Xp);
            Assert.AreEqual(450, screen.XpToNextLevel);
            Assert.AreEqual(0.5f, screen.LevelProgress, 1e-6f);
            Assert.IsTrue(screen.Weapons[0].Unlocked);
            Assert.IsTrue(screen.Weapons[1].Unlocked, "fusil d'assaut au niveau 3");
            Assert.IsFalse(screen.Weapons[2].Unlocked);
            Assert.AreEqual(rig.Config.Weapons[WeaponId.SniperRifle].UnlockLevel, screen.Weapons[2].UnlockLevel);
            Assert.AreEqual(0, screen.TotalKills);
            Assert.AreEqual("fake-user", screen.DisplayName);
            Assert.AreEqual(2, screen.Version, "chargement puis prêt");
            Assert.IsNull(LoadStates.KeyOf(screen.State));
        }

        [Test]
        public void Offline_the_profile_shows_what_the_device_knows_and_says_so()
        {
            SimRig rig = Rig(10_000_000, FakeBackendMode.Offline);
            var screen = new ProfileScreen(rig.Config);
            screen.LoadAsync(rig.Backend, rig.Sim, default).Wait();
            Assert.AreEqual(LoadState.Offline, screen.State);
            Assert.AreEqual(TextKey.ScreenOffline, LoadStates.KeyOf(screen.State));
            Assert.AreEqual(rig.Config.Progression.MaxLevel, screen.Level);
            Assert.AreEqual(-1, screen.XpToNextLevel, "niveau maximal");
            Assert.AreEqual(1f, screen.LevelProgress);
            Assert.AreEqual(-1, screen.TotalKills, "inconnu sur l'appareil");
            Assert.IsTrue(screen.Weapons.All(w => w.Unlocked));

            var failing = new ProfileScreen(rig.Config);
            failing.LoadAsync(new LeaderboardBackend(), rig.Sim, default).Wait();
            Assert.AreEqual(LoadState.Failed, failing.State, "exception du backend");
            Assert.AreEqual(TextKey.ScreenFailed, LoadStates.KeyOf(failing.State));
        }

        [Test]
        public void The_leaderboard_loads_its_pages_in_order_and_shows_the_rank_of_the_player()
        {
            var backend = new LeaderboardBackend();
            var screen = new LeaderboardScreen(backend);
            Task first = screen.SelectAsync(LeaderboardKind.Weekly, default);
            Assert.AreEqual(LoadState.Loading, screen.State);
            Assert.AreEqual(TextKey.ScreenLoading, LoadStates.KeyOf(screen.State));
            Assert.AreEqual((LeaderboardKind.Weekly, string.Empty), (backend.Calls[0].Kind, backend.Calls[0].Cursor));
            backend.Calls[0].Reply.SetResult(BackendResult<LeaderboardPage>.Success(Page(1, 50, "c2", 42)));
            first.Wait();
            Assert.AreEqual(LoadState.Ready, screen.State);
            Assert.AreEqual(50, screen.Entries.Count);
            Assert.AreEqual(42, screen.Own.Rank);
            Assert.IsTrue(screen.HasMore);

            Task more = screen.LoadMoreAsync(default);
            Assert.IsTrue(screen.LoadMoreAsync(default).IsCompleted);
            Assert.AreEqual(2, backend.Calls.Count, "une seule demande à la fois");
            Assert.AreEqual("c2", backend.Calls[1].Cursor);
            backend.Calls[1].Reply.SetResult(BackendResult<LeaderboardPage>.Success(Page(51, 3, string.Empty)));
            more.Wait();
            CollectionAssert.AreEqual(Enumerable.Range(1, 53).Select(r => (long)r), screen.Entries.Select(e => e.Rank));
            Assert.IsNull(screen.Own, "non classé");
            Assert.IsFalse(screen.HasMore);
            Assert.IsTrue(screen.LoadMoreAsync(default).IsCompleted);
            Assert.AreEqual(2, backend.Calls.Count, "dernière page : plus de demande");
            Assert.AreEqual(TextKey.LeaderboardsWeekly, LeaderboardScreen.KindKeyOf(LeaderboardKind.Weekly));
            Assert.AreEqual(TextKey.LeaderboardsBestStreak, LeaderboardScreen.KindKeyOf(LeaderboardKind.BestStreak));
        }

        [Test]
        public void A_late_answer_for_a_previous_tab_is_ignored_and_errors_have_their_state()
        {
            var backend = new LeaderboardBackend();
            var screen = new LeaderboardScreen(backend);
            Task weekly = screen.SelectAsync(LeaderboardKind.Weekly, default);
            Task best = screen.SelectAsync(LeaderboardKind.BestStreak, default);
            backend.Calls[1].Reply.SetResult(BackendResult<LeaderboardPage>.Success(Page(1, 2, string.Empty)));
            backend.Calls[0].Reply.SetResult(BackendResult<LeaderboardPage>.Success(Page(1, 50, "x")));
            Task.WaitAll(weekly, best);
            Assert.AreEqual(LeaderboardKind.BestStreak, screen.Kind);
            Assert.AreEqual(2, screen.Entries.Count);
            Assert.IsFalse(screen.HasMore);

            Task offline = screen.SelectAsync(LeaderboardKind.Weekly, default);
            backend.Calls[2].Reply.SetResult(BackendResult<LeaderboardPage>.Failure(BackendErrorCode.Offline));
            offline.Wait();
            Assert.AreEqual(LoadState.Offline, screen.State);
            Assert.AreEqual(0, screen.Entries.Count);

            Task failed = screen.SelectAsync(LeaderboardKind.Weekly, default);
            backend.Calls[3].Reply.SetException(new InvalidOperationException("panne"));
            failed.Wait();
            Assert.AreEqual(LoadState.Failed, screen.State);
        }
    }
}
