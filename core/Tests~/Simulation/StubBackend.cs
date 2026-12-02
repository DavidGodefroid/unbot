using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Backend à réponses programmées, pour les cas que <c>FakeBackend</c> ne produit pas :
    /// tâche en échec ou jamais terminée, appel qui lève, récompense qui contredit la prédiction,
    /// composition imposée.</summary>
    internal sealed class StubBackend : IBackend
    {
        public bool IsOnline => OnIsOnline();

        public Func<bool> OnIsOnline { get; set; } = () => true;

        public Func<string, Task<BackendResult<CellInfo>>> OnEnterCell { get; set; } =
            cell => Task.FromResult(BackendResult<CellInfo>.Failure(BackendErrorCode.Unknown));

        public Func<EncounterRequest, Task<BackendResult<Encounter>>> OnRequest { get; set; } =
            request => Task.FromResult(BackendResult<Encounter>.Failure(BackendErrorCode.Unknown));

        public Func<EncounterSummary, Task<BackendResult<EncounterReward>>> OnComplete { get; set; } =
            summary => Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Unknown));

        public List<EncounterRequest> Requests { get; } = new List<EncounterRequest>();

        public List<EncounterSummary> Summaries { get; } = new List<EncounterSummary>();

        /// <summary>Rencontre d'identifiant donné, robots numérotés à partir de 1.</summary>
        public static Encounter Encounter(string id, ulong seed, params RobotType[] robots)
        {
            var group = new List<EncounterRobot>();
            foreach (RobotType type in robots)
            {
                group.Add(new EncounterRobot { RobotId = (uint)(group.Count + 1), Type = type });
            }

            return new Encounter { EncounterId = id, Seed = seed, ThreatLevel = 1, Wave = 1, Robots = group };
        }

        public Func<Task<BackendResult<PlayerProfile>>> OnProfile { get; set; } = Fail<PlayerProfile>;

        public int ProfileCalls { get; private set; }

        public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken)
        {
            ProfileCalls++;
            return OnProfile();
        }

        public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => OnEnterCell(cell);

        public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return OnRequest(request);
        }

        public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken)
        {
            Summaries.Add(summary);
            return OnComplete(summary);
        }

        public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Fail<SquadTicket>();

        public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Fail<SquadTicket>();

        public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken)
        {
            return Fail<LeaderboardPage>();
        }

        private static Task<BackendResult<T>> Fail<T>()
            where T : class
        {
            return Task.FromResult(BackendResult<T>.Failure(BackendErrorCode.Unknown));
        }
    }
}
