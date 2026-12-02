using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net.Json;

namespace Game.Net
{
    /// <summary>Réglages techniques de <see cref="RpcBackend"/> ; aucun n'est un réglage d'équilibrage.</summary>
    public sealed class RpcBackendOptions
    {
        /// <summary>Délai de garde de chaque tentative (annexe C : sans réseau après 5 s, hors connexion).</summary>
        public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>Nouvelles tentatives d'un RPC idempotent après un échec réseau.</summary>
        public int MaxRetries { get; set; } = 1;

        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(300);

        /// <summary>Résumés de rencontre gardés tant que le serveur ne les a pas réglés.</summary>
        public int MaxPendingCompletions { get; set; } = 8;

        /// <summary>Délai avant de rejouer un résumé auquel il a été répondu hors contrat (refus d'un
        /// intermédiaire, corps illisible) ; doublé à chaque essai, jusqu'à <see cref="ReplayMaxDelay"/>.</summary>
        public TimeSpan ReplayBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

        public TimeSpan ReplayMaxDelay { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>Temps écoulé, monotone ; <c>null</c> : un chronomètre. Remplaçable dans les tests.</summary>
        public Func<TimeSpan> Clock { get; set; }
    }

    /// <summary>Pourquoi un résumé de rencontre a quitté la file sans réponse du serveur.</summary>
    public enum CompletionAbandonReason
    {
        /// <summary>La file était pleine : le plus ancien résumé a cédé sa place.</summary>
        QueueFull = 1,
    }

    /// <summary>
    /// <see cref="IBackend"/> sur les RPC de docs/rpc.md, par un <see cref="IRpcTransport"/>.
    /// <list type="bullet">
    /// <item>Aucune méthode ne lève d'exception : toute erreur devient un <see cref="BackendResult{T}"/>.</item>
    /// <item>Les appels passent un par un, dans l'ordre où ils ont été faits : la complétion d'une
    /// rencontre est donc toujours répondue avant la demande de la suivante.</item>
    /// <item>Chaque tentative est bornée par <see cref="RpcBackendOptions.CallTimeout"/>, même si le
    /// transport ignore le jeton d'annulation.</item>
    /// <item>Délai dépassé, réseau, HTTP 5xx, panne interne : <see cref="BackendErrorCode.Offline"/>,
    /// après <see cref="RpcBackendOptions.MaxRetries"/> nouvelles tentatives pour les RPC
    /// idempotents (tous sauf <c>rpc_create_squad</c> et <c>rpc_join_squad</c>).</item>
    /// <item>HTTP 401 ou code <c>UNAUTHENTICATED</c> : une ré-authentification, puis l'appel est
    /// refait une fois (il n'avait pas été exécuté). Si la session reste refusée, l'appel rend
    /// <see cref="BackendErrorCode.Unauthenticated"/> et <see cref="IsOnline"/> passe à faux.</item>
    /// <item>Un jeton d'annulation déjà annulé n'atteint pas le transport.</item>
    /// <item><see cref="IsOnline"/> est faux au départ, devient vrai à la première réponse du
    /// module (succès ou erreur du contrat) et faux après un échec réseau. <c>GameSimulation</c>
    /// n'appelle rien tant qu'il est faux : <c>Game.App</c> appelle <see cref="GetProfileAsync"/>
    /// au démarrage, puis de temps en temps pour revenir en ligne.</item>
    /// <item>Un majeur d'<c>api_version</c> différent, lu dans une sortie ou rendu en
    /// <c>VERSION_MISMATCH</c>, est définitif : le client refuse de jouer en ligne
    /// (<see cref="IsVersionMismatch"/>) et n'appelle plus le serveur.</item>
    /// <item>Un résumé de rencontre reste en file (<see cref="PendingCompletions"/>) tant que le
    /// serveur ne l'a pas réglé par une réponse du contrat : succès, <c>ALREADY_COMPLETED</c>,
    /// <c>EXPIRED</c>, <c>NOT_FOUND</c>, <c>IMPLAUSIBLE</c> ou <c>INVALID_ARGUMENT</c>. Réseau absent,
    /// session refusée, refus d'un intermédiaire, corps illisible : il est gardé et rejoué, dans
    /// l'ordre, avant l'appel suivant ; son sort est annoncé par <see cref="CompletionSettled"/>,
    /// ou par <see cref="CompletionAbandoned"/> si la file déborde.</item>
    /// <item>ADR 0005 : une demande de rencontre qui rend une rencontre dont le résumé est encore en
    /// file n'est pas rendue à l'appelant ; le résumé est d'abord réglé, puis la demande refaite.</item>
    /// </list>
    /// Les appels s'exécutent sur le pool de threads et les événements sont levés depuis un thread
    /// quelconque, jamais sous verrou : un gestionnaire peut rappeler ce backend.
    /// </summary>
    public sealed partial class RpcBackend : IBackend
    {
        /// <summary>
        /// Message d'un <c>ALREADY_COMPLETED</c> reçu en réponse à un REJEU : le serveur avait réglé la
        /// rencontre lors d'une tentative dont la réponse s'est perdue. Pour le client c'est un
        /// succès sans récompense connue : <see cref="BackendResult{T}"/> ne sait pas porter un
        /// succès sans valeur, donc l'erreur est rendue avec ce message et l'appli relit le profil.
        /// </summary>
        public const string SettledWithoutReward = "rencontre déjà réglée par le serveur, récompense inconnue";

        private readonly IRpcTransport _transport;
        private readonly RpcBackendOptions _options;
        private readonly PendingCompletions _pending;
        private readonly object _gate = new object();
        private readonly Func<TimeSpan> _clock;
        private Task _tail = Task.CompletedTask;
        private volatile bool _online;
        private volatile bool _versionMismatch;

        public RpcBackend(IRpcTransport transport, RpcBackendOptions options = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _options = options ?? new RpcBackendOptions();
            _pending = new PendingCompletions(_options.MaxPendingCompletions);
            _clock = _options.Clock ?? Elapsed(Stopwatch.StartNew());
        }

        /// <summary>Levé quand <see cref="IsOnline"/> change.</summary>
        public event Action<bool> OnlineChanged;

        /// <summary>
        /// Sort d'un résumé rejoué depuis la file : identifiant de la rencontre et réponse du serveur.
        /// <see cref="BackendErrorCode.AlreadyCompleted"/> y vaut succès sans récompense connue.
        /// </summary>
        public event Action<string, BackendResult<EncounterReward>> CompletionSettled;

        /// <summary>
        /// Un résumé a quitté la file sans avoir été réglé : identifiant de la rencontre et motif. Le
        /// serveur ne l'a pas reçu ; la rencontre arrivera à échéance, ce qui termine la série.
        /// </summary>
        public event Action<string, CompletionAbandonReason> CompletionAbandoned;

        public bool IsOnline => _online && !_versionMismatch;

        /// <summary>Vrai dès que le serveur a montré un majeur d'API différent : proposer la mise à jour.</summary>
        public bool IsVersionMismatch => _versionMismatch;

        /// <summary>Résumés de rencontre que le serveur n'a pas encore réglés.</summary>
        public int PendingCompletionCount => _pending.Count;

        /// <summary>Essais du résumé de cette rencontre qui ont reçu une réponse hors contrat.</summary>
        public int PendingAttemptsOf(string encounterId) => _pending.AttemptsOf(encounterId);

        public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken)
        {
            return Send(RpcIds.GetProfile, RpcCodec.EncodeGetProfile, RpcCodec.DecodeProfile, true, cancellationToken);
        }

        public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken)
        {
            return Send(RpcIds.EnterCell, () => RpcCodec.EncodeEnterCell(cell), RpcCodec.DecodeCell, true, cancellationToken);
        }

        /// <summary>
        /// Idempotent côté serveur : tant que la rencontre délivrée n'est ni complétée ni échue, une
        /// nouvelle demande la redélivre telle quelle. Elle se rejoue donc après une coupure. Si le
        /// serveur redélivre une rencontre dont le résumé est encore en file (ADR 0005), elle n'est
        /// pas rendue : le résumé est rejoué tout de suite, puis la demande refaite. Si le résumé ne
        /// peut pas être réglé, l'appel rend l'erreur du rejeu, sans rencontre.
        /// </summary>
        public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken)
        {
            return Serialize(async () =>
            {
                if (!TryEncode(() => RpcCodec.Encode(Required(request, nameof(request))), out string payload, out BackendResult<Encounter> invalid))
                {
                    return invalid;
                }

                // Chaque tour règle un résumé de la file : la boucle est bornée par sa capacité.
                for (int round = 0; round <= _options.MaxPendingCompletions; round++)
                {
                    BackendResult<Encounter> result = await FlushPending<Encounter>(cancellationToken).ConfigureAwait(false);
                    if (result.Error == BackendErrorCode.None)
                    {
                        result = (await Call(RpcIds.RequestEncounter, payload, RpcCodec.DecodeEncounter, true, cancellationToken).ConfigureAwait(false)).Result;
                    }

                    if (!result.IsSuccess || !_pending.TryGet(result.Value.EncounterId, out string summary))
                    {
                        return result;
                    }

                    BackendResult<EncounterReward> settled = await Replay(result.Value.EncounterId, summary, cancellationToken).ConfigureAwait(false);
                    if (!Settles(settled.Error))
                    {
                        return BackendResult<Encounter>.Failure(settled.Error, "le serveur redélivre une rencontre terminée dont le résumé n'est pas réglé : " + settled.Message);
                    }
                }

                return BackendResult<Encounter>.Failure(BackendErrorCode.Unknown, "le serveur redélivre sans fin des rencontres déjà terminées");
            });
        }

        /// <summary>
        /// Idempotent côté serveur : le rejeu du même résumé rend la sortie d'origine. Si la réponse
        /// n'est pas une réponse du contrat (réseau, session refusée, refus d'un intermédiaire, corps
        /// illisible), le résumé est mis en file et l'appel rend l'erreur ; la récompense arrivera
        /// par <see cref="CompletionSettled"/>.
        /// </summary>
        public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken)
        {
            return Serialize(async () =>
            {
                if (!TryEncode(() => RpcCodec.Encode(Required(summary, nameof(summary))), out string payload, out BackendResult<EncounterReward> invalid))
                {
                    return invalid;
                }

                BackendResult<EncounterReward> result = await FlushPending<EncounterReward>(cancellationToken).ConfigureAwait(false);
                if (result.Error == BackendErrorCode.None)
                {
                    result = await CompleteOnce(payload, cancellationToken).ConfigureAwait(false);
                }

                if (!Settles(result.Error) && result.Error != BackendErrorCode.VersionMismatch)
                {
                    Park(summary.EncounterId, payload, !Blocks(result.Error));
                }

                return result;
            });
        }

        public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken)
        {
            return Send(RpcIds.CreateSquad, () => RpcCodec.EncodeCreateSquad(cell), RpcCodec.DecodeSquadTicket, false, cancellationToken);
        }

        public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken)
        {
            return Send(RpcIds.JoinSquad, () => RpcCodec.EncodeJoinSquad(joinToken), RpcCodec.DecodeSquadTicket, false, cancellationToken);
        }

        public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken)
        {
            return Send(RpcIds.GetLeaderboard, () => RpcCodec.EncodeGetLeaderboard(kind, cursor), RpcCodec.DecodeLeaderboard, true, cancellationToken);
        }

        private static T Required<T>(T value, string name)
            where T : class
        {
            return value ?? throw new ArgumentNullException(name);
        }

        /// <summary>Une entrée que JSON ne peut pas porter (nombre non fini, énumération inconnue) n'atteint pas le réseau.</summary>
        private static bool TryEncode<T>(Func<string> encode, out string payload, out BackendResult<T> invalid)
            where T : class
        {
            invalid = default;
            try
            {
                payload = encode();
                return true;
            }
            catch (ArgumentException e)
            {
                payload = null;
                invalid = BackendResult<T>.Failure(BackendErrorCode.InvalidArgument, e.Message);
                return false;
            }
        }

        private Task<BackendResult<T>> Send<T>(string rpcId, Func<string> encode, Func<JsonValue, T> decode, bool idempotent, CancellationToken cancellationToken)
            where T : class
        {
            return Serialize(async () =>
            {
                if (!TryEncode(encode, out string payload, out BackendResult<T> invalid))
                {
                    return invalid;
                }

                BackendResult<T> blocked = await FlushPending<T>(cancellationToken).ConfigureAwait(false);
                return blocked.Error != BackendErrorCode.None
                    ? blocked
                    : (await Call(rpcId, payload, decode, idempotent, cancellationToken).ConfigureAwait(false)).Result;
            });
        }

        private static Func<TimeSpan> Elapsed(Stopwatch watch)
        {
            return () => watch.Elapsed;
        }

        /// <summary>Réponses du contrat qui règlent un résumé : il n'y a plus rien à rejouer.</summary>
        private static bool Settles(BackendErrorCode error)
        {
            return error == BackendErrorCode.None || error == BackendErrorCode.AlreadyCompleted || error == BackendErrorCode.Expired
                || error == BackendErrorCode.NotFound || error == BackendErrorCode.Implausible || error == BackendErrorCode.InvalidArgument;
        }

        /// <summary>Erreurs qui empêchent tout appel suivant : rien n'est envoyé tant qu'elles durent.</summary>
        private static bool Blocks(BackendErrorCode error)
        {
            return error == BackendErrorCode.Offline || error == BackendErrorCode.Unauthenticated || error == BackendErrorCode.VersionMismatch;
        }

        /// <summary>Met l'appel derrière ceux qui sont en cours : un seul RPC à la fois, dans l'ordre.
        /// Le travail part sur le pool de threads : rien, donc aucun événement, ne s'exécute sous
        /// <c>_gate</c>, même si le transport répond de façon synchrone.</summary>
        private Task<BackendResult<T>> Serialize<T>(Func<Task<BackendResult<T>>> work)
            where T : class
        {
            lock (_gate)
            {
                Task previous = _tail;
                Task<BackendResult<T>> next = Task.Run(() => After(previous, work));
                _tail = next;
                return next;
            }
        }

        private static async Task<BackendResult<T>> After<T>(Task previous, Func<Task<BackendResult<T>>> work)
            where T : class
        {
            // Les maillons de la chaîne ne lèvent jamais : voir le catch ci-dessous.
            await previous.ConfigureAwait(false);
            try
            {
                return await work().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // IBackend promet un résultat, jamais d'exception.
            catch (Exception e)
#pragma warning restore CA1031
            {
                return BackendResult<T>.Failure(BackendErrorCode.Unknown, e.GetType().Name + " : " + e.Message);
            }
        }

        private void SetOnline(bool online)
        {
            bool changed;
            lock (_gate)
            {
                changed = _online != online;
                _online = online;
            }

            if (changed && !_versionMismatch)
            {
                OnlineChanged?.Invoke(online);
            }
        }

        private void RefuseOnlinePlay()
        {
            bool wasOnline = IsOnline;
            _versionMismatch = true;
            if (wasOnline)
            {
                OnlineChanged?.Invoke(false);
            }
        }
    }
}
