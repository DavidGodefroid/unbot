using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>Lecture des tâches rendues par <see cref="IBackend"/>, sans jamais les attendre.</summary>
    internal static class BackendCalls
    {
        /// <summary>
        /// Résultat d'une tâche TERMINÉE (l'appelant a vérifié <see cref="Task.IsCompleted"/>). Une tâche
        /// en échec ou annulée, ou un résultat sans valeur ni code d'erreur, devient une erreur
        /// <see cref="BackendErrorCode.Unknown"/> : la simulation ne lève jamais d'exception pour un appel raté.
        /// </summary>
        public static BackendResult<T> Unwrap<T>(Task<BackendResult<T>> call)
            where T : class
        {
            if (call.Status != TaskStatus.RanToCompletion)
            {
                return BackendResult<T>.Failure(BackendErrorCode.Unknown, call.Exception?.GetBaseException().Message);
            }

            BackendResult<T> result = call.Result;
            return result.IsSuccess || result.Error != BackendErrorCode.None
                ? result
                : BackendResult<T>.Failure(BackendErrorCode.Unknown);
        }
    }

    /// <summary>Résumé de rencontre envoyé, en attente de sa récompense.</summary>
    internal readonly struct PendingReward
    {
        public PendingReward(Task<BackendResult<EncounterReward>> call, long predictedXp)
        {
            Call = call;
            PredictedXp = predictedXp;
        }

        public Task<BackendResult<EncounterReward>> Call { get; }

        /// <summary>Expérience prédite localement pour cette rencontre.</summary>
        public long PredictedXp { get; }
    }
}
