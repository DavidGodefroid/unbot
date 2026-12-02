using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Net
{
    /// <summary>
    /// Backend du mode hors connexion choisi par le joueur (annexe C, écran Démarrage) : aucun
    /// appel réseau, chaque méthode répond <see cref="BackendErrorCode.Offline"/> tout de suite.
    /// La spec ne permet rien d'autre hors connexion : <c>GameSimulation</c> génère alors ses
    /// groupes localement, sans score ni progression (section 5, « Solo »).
    /// </summary>
    public sealed class OfflineBackend : IBackend
    {
        public bool IsOnline => false;

        public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => Offline<PlayerProfile>();

        public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => Offline<CellInfo>();

        public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => Offline<Encounter>();

        public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => Offline<EncounterReward>();

        public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Offline<SquadTicket>();

        public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Offline<SquadTicket>();

        public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => Offline<LeaderboardPage>();

        private static Task<BackendResult<T>> Offline<T>()
            where T : class
        {
            return Task.FromResult(BackendResult<T>.Failure(BackendErrorCode.Offline, "mode hors connexion"));
        }
    }
}
