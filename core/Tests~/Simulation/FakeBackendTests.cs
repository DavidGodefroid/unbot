using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Serveur simulé : profil, cellule, modes hors ligne et erreur, latence en pas.</summary>
    public class FakeBackendTests
    {
        private const string Cell = "891f1d48a37ffff";

        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static EncounterRequest Request()
        {
            return new EncounterRequest { PlayableAreaM2 = 30f, DeviceTier = DeviceTier.A };
        }

        /// <summary>Résultat d'une tâche déjà terminée, sans jamais attendre.</summary>
        private static T Now<T>(Task<T> task)
        {
            Assert.True(task.IsCompleted);
            return task.Result;
        }

        [Fact]
        public void A_new_profile_is_level_1_with_the_pistol()
        {
            var backend = new FakeBackend(Config, 1);

            PlayerProfile profile = Now(backend.GetProfileAsync(CancellationToken.None)).Value!;

            // Annexe A : 300 points d'expérience pour le niveau 2 ; section 2 : pistolet au départ.
            Assert.Equal(1, profile.Level);
            Assert.Equal(0, profile.Xp);
            Assert.Equal(300, profile.XpNextLevel);
            Assert.Equal(WeaponId.Pistol, Assert.Single(profile.UnlockedWeapons));
            Assert.Equal(0, profile.TotalKills);
            Assert.Equal(0, backend.TotalKills);
            Assert.Equal(1, backend.Level);
            Assert.True(backend.IsOnline);
        }

        [Fact]
        public void A_known_cell_gives_its_threat_level()
        {
            var backend = new FakeBackend(Config, 1) { ThreatLevel = 4 };

            CellInfo cell = Now(backend.EnterCellAsync(Cell, CancellationToken.None)).Value!;

            Assert.Equal(4, cell.ThreatLevel);
            Assert.Equal(Cell, cell.Cell);
            Assert.Equal(1, backend.EnterCellCalls);
            Assert.Equal(BackendErrorCode.InvalidArgument, Now(backend.EnterCellAsync(string.Empty, CancellationToken.None)).Error);
        }

        [Fact]
        public void Offline_every_call_fails_at_once_with_offline()
        {
            var backend = new FakeBackend(Config, 1) { Mode = FakeBackendMode.Offline, LatencySteps = 5 };

            Assert.False(backend.IsOnline);
            Assert.Equal(BackendErrorCode.Offline, Now(backend.GetProfileAsync(CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Offline, Now(backend.EnterCellAsync("c", CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Offline, Now(backend.RequestEncounterAsync(Request(), CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Offline, Now(backend.CompleteEncounterAsync(new EncounterSummary(), CancellationToken.None)).Error);
            Assert.Equal(0, backend.PendingResponses);
            Assert.Equal(1, backend.EncounterRequests);
            Assert.Equal(1, backend.CompleteCalls);
            Assert.Empty(backend.Summaries);
        }

        [Fact]
        public void In_error_mode_the_server_is_reachable_but_every_call_fails()
        {
            var backend = new FakeBackend(Config, 1) { Mode = FakeBackendMode.Error };

            Assert.True(backend.IsOnline);
            Assert.Equal(BackendErrorCode.Unknown, Now(backend.GetProfileAsync(CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Unknown, Now(backend.EnterCellAsync("c", CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Unknown, Now(backend.RequestEncounterAsync(Request(), CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Unknown, Now(backend.CompleteEncounterAsync(new EncounterSummary(), CancellationToken.None)).Error);
            Assert.Empty(backend.Delivered);
        }

        [Fact]
        public void Squads_and_leaderboards_are_not_simulated()
        {
            var backend = new FakeBackend(Config, 1);

            Assert.Equal(BackendErrorCode.Unknown, Now(backend.CreateSquadAsync("c", CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Unknown, Now(backend.JoinSquadAsync("jeton", CancellationToken.None)).Error);
            Assert.Equal(BackendErrorCode.Unknown, Now(backend.GetLeaderboardAsync(LeaderboardKind.Weekly, string.Empty, CancellationToken.None)).Error);
        }

        [Fact]
        public void With_latency_a_response_arrives_after_that_many_steps()
        {
            var backend = new FakeBackend(Config, 1) { LatencySteps = 3 };
            Task<BackendResult<CellInfo>> first = backend.EnterCellAsync(Cell, CancellationToken.None);
            backend.AdvanceStep();
            backend.LatencySteps = 1;
            Task<BackendResult<PlayerProfile>> second = backend.GetProfileAsync(CancellationToken.None);

            Assert.Equal(2, backend.PendingResponses);
            Assert.False(first.IsCompleted || second.IsCompleted);

            // La seconde réponse, plus rapide, arrive avant la première.
            backend.AdvanceStep();
            Assert.True(second.IsCompleted);
            Assert.False(first.IsCompleted);

            backend.AdvanceStep();
            Assert.True(Now(first).IsSuccess);
            Assert.Equal(0, backend.PendingResponses);
        }

        [Fact]
        public async Task A_request_or_a_summary_is_required()
        {
            var backend = new FakeBackend(Config, 1);

            Assert.Throws<System.ArgumentNullException>(() => new FakeBackend(null!, 1));
            await Assert.ThrowsAsync<System.ArgumentNullException>(() => backend.RequestEncounterAsync(null!, CancellationToken.None));
            await Assert.ThrowsAsync<System.ArgumentNullException>(() => backend.CompleteEncounterAsync(null!, CancellationToken.None));
        }
    }
}
