using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Tous les accès de la simulation à <see cref="IBackend"/>. Aucun ne laisse sortir d'exception et
    /// aucune tâche n'est attendue : un appel qui lève, qui rend <c>null</c>, une tâche en échec ou
    /// annulée, un résultat sans valeur ni code d'erreur deviennent une erreur
    /// <see cref="BackendErrorCode.Unknown"/>, que la simulation traite comme une absence de réseau
    /// (docs/spec.md, section 5 : le jeu reste jouable hors connexion).
    /// </summary>
    internal static class BackendCalls
    {
        // CA1031 : attraper toute exception est ici le but. Le backend est du code extérieur (réseau,
        // sérialisation) ; quoi qu'il lève, la simulation doit finir son pas et se replier en local.
#pragma warning disable CA1031
        public static bool IsOnline(IBackend backend)
        {
            try
            {
                return backend.IsOnline;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static Task<BackendResult<CellInfo>> EnterCell(IBackend backend, string cell, CancellationToken token)
        {
            try
            {
                return backend.EnterCellAsync(cell, token) ?? Failed<CellInfo>(null);
            }
            catch (Exception exception)
            {
                return Failed<CellInfo>(exception.Message);
            }
        }

        public static Task<BackendResult<Encounter>> RequestEncounter(IBackend backend, EncounterRequest request, CancellationToken token)
        {
            try
            {
                return backend.RequestEncounterAsync(request, token) ?? Failed<Encounter>(null);
            }
            catch (Exception exception)
            {
                return Failed<Encounter>(exception.Message);
            }
        }

        public static Task<BackendResult<EncounterReward>> CompleteEncounter(IBackend backend, EncounterSummary summary, CancellationToken token)
        {
            try
            {
                return backend.CompleteEncounterAsync(summary, token) ?? Failed<EncounterReward>(null);
            }
            catch (Exception exception)
            {
                return Failed<EncounterReward>(exception.Message);
            }
        }
#pragma warning restore CA1031

        /// <summary>
        /// Résultat d'une tâche TERMINÉE (l'appelant a vérifié <see cref="Task.IsCompleted"/>). Lire
        /// l'exception d'une tâche en échec la marque comme observée.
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

        private static Task<BackendResult<T>> Failed<T>(string? message)
            where T : class
        {
            return Task.FromResult(BackendResult<T>.Failure(BackendErrorCode.Unknown, message));
        }
    }

    /// <summary>Résumé de rencontre envoyé, en attente de sa récompense.</summary>
    internal readonly struct PendingReward
    {
        public PendingReward(Task<BackendResult<EncounterReward>> call, long predictedXp, int waitedSteps = 0)
        {
            Call = call;
            PredictedXp = predictedXp;
            WaitedSteps = waitedSteps;
        }

        public Task<BackendResult<EncounterReward>> Call { get; }

        /// <summary>Expérience prédite localement pour cette rencontre.</summary>
        public long PredictedXp { get; }

        /// <summary>Pas de jeu, hors pause, où la simulation a trouvé l'appel encore en attente.</summary>
        public int WaitedSteps { get; }

        public PendingReward AfterOneMoreStep() => new PendingReward(Call, PredictedXp, WaitedSteps + 1);
    }
}
