using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;
using Game.Core.Simulation;

namespace Game.Core.Testing
{
    /// <summary>Comportement de <see cref="FakeBackend"/>.</summary>
    public enum FakeBackendMode
    {
        /// <summary>Le serveur répond.</summary>
        Online = 0,

        /// <summary>Serveur injoignable : <see cref="IBackend.IsOnline"/> est faux, tout appel rend <c>Offline</c>.</summary>
        Offline = 1,

        /// <summary>Le serveur se dit en ligne mais chaque appel rend une erreur interne (<c>Unknown</c>).</summary>
        Error = 2,
    }

    /// <summary>
    /// Serveur simulé pour les tests, sans réseau ni horloge. En ligne, il compose les rencontres avec
    /// <see cref="EncounterGenerator"/> comme le ferait le serveur, tient le profil du joueur (expérience,
    /// série, groupes détruits), contrôle grossièrement chaque résumé et rend la récompense recalculée.
    /// </summary>
    /// <remarks>
    /// Latence : avec <see cref="LatencySteps"/> à zéro, la tâche rendue est déjà terminée. Sinon elle
    /// se termine au <see cref="AdvanceStep"/> numéro <c>LatencySteps</c> après l'appel ; le banc d'essai
    /// appelle <see cref="AdvanceStep"/> une fois avant chaque pas de simulation. Le résultat est
    /// calculé à l'appel, seul son retour est différé. Contrôles d'un résumé (<c>IMPLAUSIBLE</c> sinon) :
    /// durée et dégâts positifs ou nuls, au moins un tir par robot détruit, robots détruits tous
    /// délivrés et distincts, instants croissants et dans la durée, durée non nulle s'il y a un kill.
    /// </remarks>
    public sealed partial class FakeBackend : IBackend
    {
        private readonly BalanceConfig _config;
        private readonly SeededRandom _random;
        private readonly Progression _progression;
        private readonly StreakScore _streak;
        private readonly List<Pending> _pending = new List<Pending>();
        private readonly List<EncounterSummary> _summaries = new List<EncounterSummary>();
        private readonly List<Encounter> _delivered = new List<Encounter>();
        private readonly List<EncounterSummary> _replay = new List<EncounterSummary>();
        private readonly List<EncounterRequest> _requests = new List<EncounterRequest>();
        private readonly List<(EncounterSummary, TaskCompletionSource<BackendResult<EncounterReward>>)> _held =
            new List<(EncounterSummary, TaskCompletionSource<BackendResult<EncounterReward>>)>();
        private bool _holdsSummaries;
        private long _step;

        public FakeBackend(BalanceConfig config, ulong seed, long totalXp = 0)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _random = new SeededRandom(seed);
            _progression = new Progression(config.Progression, config.Weapons, totalXp);
            _streak = new StreakScore(config.Player, config.Robots);
            ThreatLevel = config.Spawn.ThreatMin;
        }

        public FakeBackendMode Mode { get; set; }

        /// <summary>
        /// Vrai : comme <c>Game.Net</c>, le backend garde les résumés reçus hors ligne (il répond
        /// <c>Offline</c>) et les rejoue au serveur, dans l'ordre, au premier appel fait une fois
        /// revenu en ligne. Faux par défaut : un résumé reçu hors ligne est perdu.
        /// </summary>
        public bool ReplaysSummaries { get; set; }

        /// <summary>Résumés gardés en attente de rejeu.</summary>
        public int QueuedSummaries => _replay.Count;

        /// <summary>
        /// Vrai : comme le serveur (ADR 0005), une demande faite alors qu'une rencontre délivrée n'a
        /// pas encore reçu son résumé redélivre cette rencontre à l'identique, sans lire le reste de
        /// l'entrée (voir <see cref="AppliesStreakEndedOnRedelivery"/> pour <c>StreakEnded</c>). Faux par
        /// défaut : chaque demande compose une rencontre.
        /// </summary>
        public bool RedeliversOpenEncounter { get; set; }

        /// <summary>
        /// Vrai par défaut, comme le serveur de l'ADR 0007 : <c>StreakEnded</c> termine la série aussi
        /// quand la rencontre en cours est redélivrée, qui est alors créditée dans la nouvelle série.
        /// Faux : serveur de l'ADR 0006, qui ne lit le champ que pour composer une rencontre nouvelle.
        /// </summary>
        public bool AppliesStreakEndedOnRedelivery { get; set; } = true;

        /// <summary>Vrai : serveur d'avant l'ADR 0006, qui ne lit jamais <c>StreakEnded</c>. Faux par défaut.</summary>
        public bool IgnoresStreakEnded { get; set; }

        /// <summary>
        /// Retard d'acheminement des résumés, en appels à <see cref="AdvanceStep"/> : le serveur simulé
        /// ne reçoit (et ne juge) un résumé qu'après ce délai, auquel s'ajoute <see cref="LatencySteps"/>
        /// pour le retour de la réponse. Zéro par défaut : le résumé est jugé à l'appel.
        /// </summary>
        public int SummaryDelaySteps { get; set; }

        /// <summary>
        /// Vrai : les résumés reçus en ligne restent en route (le serveur simulé ne les voit pas) jusqu'à
        /// ce que la propriété repasse à faux ; ils sont alors jugés, dans l'ordre d'envoi, au prochain
        /// <see cref="AdvanceStep"/>, et leur réponse suit après <see cref="LatencySteps"/>.
        /// </summary>
        public bool HoldsSummaries
        {
            get => _holdsSummaries;
            set
            {
                _holdsSummaries = value;
                for (int i = 0; !value && i < _held.Count; i++)
                {
                    (EncounterSummary summary, TaskCompletionSource<BackendResult<EncounterReward>> source) = _held[i];
                    _pending.Add(new Pending(_step + 1 + Math.Max(0, LatencySteps), () => source.SetResult(Receive(summary))));
                }

                _held.Clear();
            }
        }

        /// <summary>Résumés retenus par <see cref="HoldsSummaries"/>.</summary>
        public int HeldSummaries => _held.Count;

        /// <summary>
        /// Nombre de prochaines demandes de rencontre dont la réponse se perd : le serveur simulé ouvre
        /// la rencontre (il la redélivrera), le client reçoit <c>Offline</c>. Décompté à chaque perte.
        /// </summary>
        public int LosesEncounterResponses { get; set; }

        /// <summary>
        /// Nombre de prochains résumés dont la réponse est illisible : le serveur simulé les juge et les
        /// crédite, le client reçoit <c>Unknown</c>. Décompté à chaque réponse perdue ainsi.
        /// </summary>
        public int GarblesRewards { get; set; }

        /// <summary>Nombre d'appels à <see cref="AdvanceStep"/> avant qu'une réponse soit disponible.</summary>
        public int LatencySteps { get; set; }

        /// <summary>Menace des cellules connues ; une demande sans cellule reçoit la menace par défaut.</summary>
        public int ThreatLevel { get; set; }

        /// <inheritdoc />
        public bool IsOnline => Mode != FakeBackendMode.Offline;

        public int EnterCellCalls { get; private set; }

        public int EncounterRequests { get; private set; }

        /// <summary>Demandes reçues en ligne, dans l'ordre.</summary>
        public IReadOnlyList<EncounterRequest> Requests => _requests;

        /// <summary>Demandes qui ont rendu la rencontre en cours au lieu d'en composer une.</summary>
        public int Redeliveries { get; private set; }

        /// <summary>Séries terminées parce qu'une demande portait <c>StreakEnded</c> (ADR 0006).</summary>
        public int StreakEndsDeclared { get; private set; }

        public int CompleteCalls { get; private set; }

        /// <summary>Résumés refusés par les contrôles de vraisemblance.</summary>
        public int Rejections { get; private set; }

        /// <summary>Groupes détruits dans la série, vus du serveur.</summary>
        public int GroupsDestroyedInStreak { get; private set; }

        /// <summary>Rencontres délivrées, dans l'ordre.</summary>
        public IReadOnlyList<Encounter> Delivered => _delivered;

        /// <summary>Résumés reçus, acceptés ou non, dans l'ordre.</summary>
        public IReadOnlyList<EncounterSummary> Summaries => _summaries;

        /// <summary>Réponses pas encore rendues.</summary>
        public int PendingResponses => _pending.Count;

        /// <summary>Robots détruits crédités depuis le début.</summary>
        public long TotalKills { get; private set; }

        public long TotalXp => _progression.TotalXp;

        public int Level => _progression.Level;

        public long StreakScore => _streak.Score;

        /// <summary>Robots détruits dans la série, vus du serveur.</summary>
        public int StreakKills => _streak.Kills;

        public float Multiplier => _streak.Multiplier;

        /// <summary>Meilleur score de série, vu du serveur.</summary>
        public long BestStreakScore => _streak.BestScore;

        /// <summary>Un pas de simulation s'est écoulé : termine les tâches arrivées à échéance, dans l'ordre des appels.</summary>
        public void AdvanceStep()
        {
            _step++;
            for (int i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].DueStep <= _step)
                {
                    Action complete = _pending[i].Complete;
                    _pending.RemoveAt(i--);
                    complete();
                }
            }
        }

        /// <inheritdoc />
        public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken)
        {
            if (Refuses(out BackendResult<PlayerProfile> refusal))
            {
                return Deliver(refusal);
            }

            var unlocked = new List<WeaponId>();
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (_progression.IsUnlocked(weapon.Id))
                {
                    unlocked.Add(weapon.Id);
                }
            }

            return Deliver(BackendResult<PlayerProfile>.Success(new PlayerProfile
            {
                UserId = "fake-user",
                DisplayName = "fake-user",
                Level = _progression.Level,
                Xp = _progression.TotalXp,
                XpNextLevel = _progression.XpNextLevel,
                UnlockedWeapons = unlocked,
                BestStreak = _streak.BestScore,
                TotalKills = TotalKills,
            }));
        }

        /// <inheritdoc />
        public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken)
        {
            EnterCellCalls++;
            if (Refuses(out BackendResult<CellInfo> refusal))
            {
                return Deliver(refusal);
            }

            return Deliver(string.IsNullOrEmpty(cell)
                ? BackendResult<CellInfo>.Failure(BackendErrorCode.InvalidArgument, "cell")
                : BackendResult<CellInfo>.Success(new CellInfo { Cell = cell, ThreatLevel = ThreatLevel, PeriodEndsAt = DateTimeOffset.MaxValue }));
        }

        /// <inheritdoc />
        public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken)
        {
            _ = request ?? throw new ArgumentNullException(nameof(request));
            EncounterRequests++;
            if (Refuses(out BackendResult<Encounter> result))
            {
                return Deliver(result);
            }

            Replay();

            _requests.Add(request);
            result = BackendResult<Encounter>.Failure(BackendErrorCode.Unknown, "rencontres non simulées");
            Compose(request, ref result);
            if (result.IsSuccess && LosesEncounterResponses > 0)
            {
                LosesEncounterResponses--;
                result = BackendResult<Encounter>.Failure(BackendErrorCode.Offline, "réponse perdue");
            }

            return Deliver(result);
        }

        /// <inheritdoc />
        public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken)
        {
            _ = summary ?? throw new ArgumentNullException(nameof(summary));
            CompleteCalls++;
            if (Refuses(out BackendResult<EncounterReward> result))
            {
                if (Mode == FakeBackendMode.Offline && ReplaysSummaries)
                {
                    _replay.Add(summary);
                }

                return Deliver(result);
            }

            Replay();
            if (_holdsSummaries)
            {
                var held = new TaskCompletionSource<BackendResult<EncounterReward>>();
                _held.Add((summary, held));
                return held.Task;
            }

            if (SummaryDelaySteps > 0)
            {
                // Le résumé est en route : le serveur ne le voit qu'à son arrivée.
                var source = new TaskCompletionSource<BackendResult<EncounterReward>>();
                _pending.Add(new Pending(_step + SummaryDelaySteps + Math.Max(0, LatencySteps), () => source.SetResult(Receive(summary))));
                return source.Task;
            }

            return Deliver(Receive(summary));
        }

        /// <inheritdoc />
        public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken)
        {
            return Deliver(BackendResult<SquadTicket>.Failure(BackendErrorCode.Unknown, "escouade non simulée"));
        }

        /// <inheritdoc />
        public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken)
        {
            return Deliver(BackendResult<SquadTicket>.Failure(BackendErrorCode.Unknown, "escouade non simulée"));
        }

        /// <inheritdoc />
        public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken)
        {
            return Deliver(BackendResult<LeaderboardPage>.Failure(BackendErrorCode.Unknown, "classement non simulé"));
        }

        private BackendResult<EncounterReward> Receive(EncounterSummary summary)
        {
            _summaries.Add(summary);
            BackendResult<EncounterReward> result = BackendResult<EncounterReward>.Failure(BackendErrorCode.Unknown, "rencontres non simulées");
            Judge(summary, ref result);
            if (GarblesRewards > 0)
            {
                GarblesRewards--;
                result = BackendResult<EncounterReward>.Failure(BackendErrorCode.Unknown, "réponse illisible");
            }

            return result;
        }

        /// <summary>De retour en ligne : les résumés gardés sont jugés et crédités, dans l'ordre de leur envoi.</summary>
        private void Replay()
        {
            for (int i = 0; i < _replay.Count; i++)
            {
                _summaries.Add(_replay[i]);
                BackendResult<EncounterReward> ignored = default;
                Judge(_replay[i], ref ignored);
            }

            _replay.Clear();
        }

        private bool Refuses<T>(out BackendResult<T> refusal)
            where T : class
        {
            refusal = Mode == FakeBackendMode.Offline ? BackendResult<T>.Failure(BackendErrorCode.Offline)
                : Mode == FakeBackendMode.Error ? BackendResult<T>.Failure(BackendErrorCode.Unknown, "erreur interne simulée")
                : default;
            return Mode != FakeBackendMode.Online;
        }

        private Task<BackendResult<T>> Deliver<T>(BackendResult<T> result)
            where T : class
        {
            if (LatencySteps <= 0 || Mode == FakeBackendMode.Offline)
            {
                return Task.FromResult(result);
            }

            var source = new TaskCompletionSource<BackendResult<T>>();
            _pending.Add(new Pending(_step + LatencySteps, () => source.SetResult(result)));
            return source.Task;
        }

        partial void Compose(EncounterRequest request, ref BackendResult<Encounter> result);

        partial void Judge(EncounterSummary summary, ref BackendResult<EncounterReward> result);

        private readonly struct Pending
        {
            public Pending(long dueStep, Action complete)
            {
                DueStep = dueStep;
                Complete = complete;
            }

            public long DueStep { get; }

            public Action Complete { get; }
        }
    }
}
