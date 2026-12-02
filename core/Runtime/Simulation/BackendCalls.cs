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

        public static Task<BackendResult<PlayerProfile>> GetProfile(IBackend backend, CancellationToken token)
        {
            try
            {
                return backend.GetProfileAsync(token) ?? Failed<PlayerProfile>(null);
            }
            catch (Exception exception)
            {
                return Failed<PlayerProfile>(exception.Message);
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

    /// <summary>Ce qu'une rencontre créditée a compté d'avance, à confirmer ou à retirer selon la
    /// réponse du serveur à son résumé.</summary>
    internal readonly struct EncounterStake
    {
        public EncounterStake(long predictedXp, int streak, long points, long recordedScore, int kills, int sequence = 0, bool died = false, long creditedSinceDeclaration = 0)
        {
            CreditedSinceDeclaration = creditedSinceDeclaration;
            Died = died;
            Sequence = sequence;
            PredictedXp = predictedXp;
            Streak = streak;
            Points = points;
            RecordedScore = recordedScore;
            Kills = kills;
        }

        /// <summary>Rang du résumé parmi ceux remis au backend, croissant.</summary>
        public int Sequence { get; }

        /// <summary>Expérience prédite localement pour cette rencontre.</summary>
        public long PredictedXp { get; }

        /// <summary>Numéro de la série (<c>StreakScore.Generation</c>) où cette rencontre a été jouée.</summary>
        public int Streak { get; }

        /// <summary>Points de série comptés comme enregistrés pendant cette rencontre.</summary>
        public long Points { get; }

        /// <summary>Part enregistrée du score de la série à la fin de cette rencontre.</summary>
        public long RecordedScore { get; }

        /// <summary>Robots détruits dans la série à la fin de cette rencontre ; zéro si elle finit par une mort.</summary>
        public int Kills { get; }

        /// <summary>Vrai si le résumé de cette rencontre déclare la mort du joueur.</summary>
        public bool Died { get; }

        /// <summary>Points enregistrés dans les rencontres créditées depuis la dernière déclaration de fin
        /// de série acquittée, celle-ci comprise : tout ce que la nouvelle série du serveur peut contenir.</summary>
        public long CreditedSinceDeclaration { get; }

        /// <summary>Même enjeu, dont l'expérience prédite est déjà comprise dans un total confirmé
        /// par une récompense plus récente.</summary>
        public EncounterStake Settled() => new EncounterStake(0, Streak, Points, RecordedScore, Kills, Sequence, Died, CreditedSinceDeclaration);
    }

    /// <summary>Résumé de rencontre envoyé, en attente de sa récompense.</summary>
    internal readonly struct PendingReward
    {
        public PendingReward(Task<BackendResult<EncounterReward>> call, in EncounterStake stake, int waitedSteps = 0)
        {
            Call = call;
            Stake = stake;
            WaitedSteps = waitedSteps;
        }

        public Task<BackendResult<EncounterReward>> Call { get; }

        public EncounterStake Stake { get; }

        /// <summary>Pas de jeu, hors pause, où la simulation a trouvé l'appel encore en attente.</summary>
        public int WaitedSteps { get; }

        public PendingReward AfterOneMoreStep() => new PendingReward(Call, Stake, WaitedSteps + 1);

        public PendingReward Settled() => new PendingReward(Call, Stake.Settled(), WaitedSteps);
    }
}
