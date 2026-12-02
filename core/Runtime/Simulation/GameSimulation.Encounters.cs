using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Spawning;

namespace Game.Core.Simulation
{
    /// <content>
    /// Cycle des groupes (section 2, « Monde permanent », et section 5, « Solo »). À la fin du scan :
    /// <c>EnterCellAsync</c> si une cellule est connue, puis <c>RequestEncounterAsync</c>. Toute
    /// réponse qui n'est pas un succès (hors connexion, erreur du contrat, tâche en échec, appel qui
    /// lève, appel sans réponse après le délai de garde) donne un groupe généré localement avec la
    /// menace par défaut, sans score ni progression crédités. Le repli ne vaut que pour ce groupe :
    /// le suivant est de nouveau demandé au serveur. Le résumé d'une rencontre délivrée par le
    /// serveur est TOUJOURS remis à <c>CompleteEncounterAsync</c>, que <c>IsOnline</c> soit vrai ou
    /// non : c'est le backend qui décide (il peut garder les résumés et les rejouer). S'il répond
    /// <c>Offline</c>, ou ne répond pas dans le délai de garde, ce que la rencontre a compté d'avance
    /// est gardé comme « non confirmé » (<see cref="UnconfirmedXp"/>) jusqu'à la première récompense
    /// reçue ensuite, qui fait foi. Seule une rencontre générée localement n'envoie rien. Si le
    /// serveur redélivre la rencontre qui vient d'être terminée (demande idempotente, ADR 0005),
    /// son résumé n'est pas encore arrivé : la simulation redemande après
    /// <see cref="GameSimulationOptions.RedeliveryRetrySeconds"/>, au plus
    /// <see cref="GameSimulationOptions.RedeliveryRetries"/> fois, puis joue ce groupe en local. Les réponses aux résumés envoyés sont lues
    /// indépendamment les unes des autres, chacune avec son délai de garde ; au plus
    /// <see cref="MaxPendingRewards"/> sont attendues à la fois, la plus ancienne étant abandonnée.
    /// Le hasard d'une rencontre (placement, IA des robots) vient de sa graine, sur un flux distinct
    /// de celui qui a servi à la composer. Quand tous les robots placés sont détruits :
    /// <c>CompleteEncounterAsync</c>, délai tiré dans <c>next_group_delay_s</c>, groupe suivant.
    /// Si aucun robot n'a de point d'apparition valide, la rencontre est gardée
    /// (<see cref="EncounterPhase.Placing"/>) : le placement est retenté toutes les
    /// <see cref="GameSimulationOptions.SpawnRetrySeconds"/>, sans rien redemander au serveur, et
    /// <see cref="GameEventKind.NoRoomToSpawn"/> est émis une fois. Dès qu'un robot au moins est
    /// placé, le groupe commence ; les autres restent comptés comme non placés. À la mort du
    /// joueur, la rencontre s'arrête là : résumé envoyé avec <c>died</c>, robots retirés.
    /// </content>
    public sealed partial class GameSimulation
    {
        /// <summary>Flux du générateur d'une rencontre, distinct du flux par défaut qui la compose.</summary>
        private const ulong EncounterStream = 0x9E3779B97F4A7C15UL;

        /// <summary>Borne technique de la file des récompenses attendues. Avec un groupe toutes les
        /// 20 s au moins et un délai de garde de 10 s, elle n'en contient qu'une en pratique.</summary>
        private const int MaxPendingRewards = 4;

        /// <summary>Borne technique des identifiants de rencontres déjà reçues gardés en mémoire.</summary>
        private const int MaxKnownEncounters = 8;

        private readonly List<RobotEvent> _robotEvents = new List<RobotEvent>();
        private readonly List<PendingReward> _rewardCalls = new List<PendingReward>();
        private GroupSpawner _spawner = null!;
        private RobotSystem _robots = null!;
        private IRandom _encounterRandom = null!;
        private Task<BackendResult<CellInfo>>? _cellCall;
        private Task<BackendResult<Encounter>>? _encounterCall;
        private Encounter? _encounter;
        private List<EncounterKill> _kills = new List<EncounterKill>();
        private bool _credited;
        private int _threat;
        private int _placed;
        private int _encounterSteps;
        private int _shots;
        private int _damageTaken;
        private long _predictedXp;
        private long _recordedPoints;
        private int _streakGeneration;
        private float _nextGroupSeconds;
        private int _timeoutSteps;
        private int _waitedSteps;
        private int _summarySequence;
        private string _lastCompletedId = string.Empty;
        private int _redeliveryRetries;
        private int _retrySteps;
        private int _retryIn;
        private bool _streakEndUndeclared;
        private bool _requestDeclaresStreakEnd;
        private int _lowerOnlyFromStreak = int.MaxValue;
        private readonly string[] _knownEncounters = new string[MaxKnownEncounters];
        private int _knownCount;
        private int _knownNext;
        private Task<BackendResult<Encounter>>? _abandonedEncounterCall;

        public EncounterPhase EncounterPhase { get; private set; }

        /// <summary>Robots présents, par identifiant croissant ; un robot détruit y reste le temps de son explosion.</summary>
        public IReadOnlyList<Robot> Robots => _robots.Robots;

        /// <summary>Rang du groupe en cours ou du dernier groupe, à partir de 1 ; 0 avant le premier.</summary>
        public int Wave { get; private set; }

        /// <summary>Menace de la rencontre en cours ou de la dernière.</summary>
        public int ThreatLevel => _threat;

        /// <summary>Menace de la cellule rendue par <c>rpc_enter_cell</c>, 0 si elle n'est pas connue.</summary>
        public int CellThreatLevel { get; private set; }

        /// <summary>
        /// Vrai si le serveur a délivré la rencontre en cours ou la dernière : ses points seront
        /// enregistrés et son expérience créditée. Faux pour un groupe généré localement (hors
        /// connexion, serveur en erreur ou muet) : le score de série et le multiplicateur restent
        /// affichés, mais rien n'est enregistré (section 5). L'interface s'en sert pour dire
        /// « hors connexion, score non enregistré ».
        /// </summary>
        public bool IsEncounterCredited => _credited;

        /// <summary>Robots apparus dans le groupe en cours ou le dernier.</summary>
        public int PlacedRobots => _placed;

        /// <summary>Robots du groupe en cours qui n'ont pas trouvé de point d'apparition valide.</summary>
        public int UnplacedRobots { get; private set; }

        /// <summary>Robots non placés depuis le début de la partie.</summary>
        public int UnplacedRobotsTotal { get; private set; }

        /// <summary>Groupes détruits dans la série : c'est ce qui rend le groupe suivant « un peu plus fort ».</summary>
        public int GroupsDestroyedInStreak { get; private set; }

        /// <summary>Secondes avant la demande du groupe suivant, pendant <see cref="EncounterPhase.Intermission"/>.</summary>
        public float NextGroupSeconds => EncounterPhase == EncounterPhase.Intermission ? MathF.Max(0f, _nextGroupSeconds) : 0f;

        /// <summary>
        /// Vrai tant que le serveur n'a pas appris la fin de la dernière série (ADR 0006) : le joueur
        /// est mort dans un groupe généré localement, ou le résumé qui déclarait sa mort n'a pas été
        /// confirmé. Chaque demande de rencontre porte alors <c>StreakEnded</c>, jusqu'à ce qu'une
        /// demande qui le portait délivre une rencontre nouvelle.
        /// </summary>
        public bool StreakEndUndeclared => _streakEndUndeclared;

        /// <summary>Dernier résumé de rencontre construit, envoyé ou non.</summary>
        public EncounterSummary? LastSummary { get; private set; }

        private static int StepsToMs(int steps) => (int)Math.Min(int.MaxValue, (long)steps * 1000 / StepsPerSecond);

        partial void InitEncounters()
        {
            _spawner = new GroupSpawner(_config);
            _robots = new RobotSystem(_config.Robots, _robotEvents, _options.Robots);
            _threat = _config.Spawn.ThreatDefaultWithoutLocation;
            _timeoutSteps = (int)Math.Clamp(Math.Ceiling(_options.BackendTimeoutSeconds * StepsPerSecond), 1.0, int.MaxValue);
            _retrySteps = (int)Math.Clamp(Math.Ceiling(_options.SpawnRetrySeconds * StepsPerSecond), 1.0, int.MaxValue);
        }

        partial void OnScanCompleted()
        {
            // Hors combat : les tampons de recherche de chemin sont alloués ici, pas au premier robot qui marche.
            _robots.Prepare(_geometry);
            if (BackendCalls.IsOnline(_backend) && _options.Cell.Length > 0)
            {
                _cellCall = BackendCalls.EnterCell(_backend, _options.Cell, _options.CancellationToken);
                _waitedSteps = 0;
                EncounterPhase = EncounterPhase.EnteringCell;
            }
            else
            {
                RequestEncounter();
            }
        }

        partial void PollBackend()
        {
            for (int i = 0; i < _rewardCalls.Count; i++)
            {
                PendingReward pending = _rewardCalls[i].AfterOneMoreStep();
                if (pending.Call.IsCompleted)
                {
                    _rewardCalls.RemoveAt(i--);
                    BackendResult<EncounterReward> reward = BackendCalls.Unwrap(pending.Call);
                    if (reward.IsSuccess && !ResponseValidation.IsWellFormed(reward.Value, _player.Progression.MaxLevel))
                    {
                        // Valeurs aberrantes : ignorée, comme une réponse absente ; la prédiction reste non confirmée.
                        Emit(new GameEvent(GameEventKind.InvalidBackendResponse, _step, detail: 1));
                        ApplyReward(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline), pending.Stake);
                        LastBackendError = BackendErrorCode.Unknown;
                    }
                    else
                    {
                        ApplyReward(reward, pending.Stake);
                    }
                }
                else if (pending.WaitedSteps >= _timeoutSteps)
                {
                    // Sans réponse : rien n'est crédité, et la réponse tardive ne sera pas lue.
                    _rewardCalls.RemoveAt(i--);
                    ApplyReward(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline), pending.Stake);
                }
                else
                {
                    _rewardCalls[i] = pending;
                }
            }

            if (_abandonedEncounterCall != null && _abandonedEncounterCall.IsCompleted)
            {
                // Réponse arrivée trop tard pour servir : le serveur a quand même ouvert cette
                // rencontre, il la redélivrera. Elle n'est pas « nouvelle » pour l'ADR 0006.
                BackendResult<Encounter> late = BackendCalls.Unwrap(_abandonedEncounterCall);
                _abandonedEncounterCall = null;
                if (late.IsSuccess && late.Value != null)
                {
                    RememberEncounter(late.Value.EncounterId);
                }
            }

            bool waiting = _cellCall != null || _encounterCall != null;
            _waitedSteps += waiting ? 1 : 0;
            if (waiting && !(_cellCall ?? (Task)_encounterCall!).IsCompleted && _waitedSteps >= _timeoutSteps)
            {
                // Le serveur ne répond pas : ce groupe sera local, la réponse tardive ignorée.
                _cellCall = null;
                AbandonEncounterCall();
                StartLocalEncounter(BackendErrorCode.Offline);
            }
            else if (_cellCall != null && _cellCall.IsCompleted)
            {
                BackendResult<CellInfo> cell = BackendCalls.Unwrap(_cellCall);
                _cellCall = null;
                if (cell.IsSuccess)
                {
                    CellThreatLevel = cell.Value!.ThreatLevel;
                    RequestEncounter();
                }
                else
                {
                    StartLocalEncounter(cell.Error);
                }
            }
            else if (_encounterCall != null && _encounterCall.IsCompleted)
            {
                BackendResult<Encounter> encounter = BackendCalls.Unwrap(_encounterCall);
                _encounterCall = null;
                if (encounter.IsSuccess && !ResponseValidation.IsWellFormed(encounter.Value))
                {
                    // Succès mal formé : traité comme une erreur du backend, groupe local.
                    Emit(new GameEvent(GameEventKind.InvalidBackendResponse, _step, detail: 0));
                    encounter = BackendResult<Encounter>.Failure(BackendErrorCode.Unknown, "rencontre mal formée");
                }

                bool redelivered = encounter.IsSuccess && _lastCompletedId.Length > 0
                    && string.Equals(encounter.Value!.EncounterId, _lastCompletedId, StringComparison.Ordinal);
                if (redelivered && _redeliveryRetries < _options.RedeliveryRetries)
                {
                    // Le serveur n'a pas encore reçu le résumé de cette rencontre, déjà jouée : il est en
                    // route. Nouvelle demande après un court délai, sans passer en local.
                    _redeliveryRetries++;
                    _nextGroupSeconds = (float)Math.Max(Dt, _options.RedeliveryRetrySeconds);
                    EncounterPhase = EncounterPhase.Intermission;
                }
                else if (encounter.IsSuccess && !redelivered)
                {
                    // Rencontre nouvelle : le serveur a terminé la série avant de la composer. Une
                    // redélivrance (rencontre déjà reçue) ne lit pas l'entrée : la déclaration reste à faire.
                    string id = encounter.Value!.EncounterId ?? string.Empty;
                    _streakEndUndeclared &= !(_requestDeclaresStreakEnd && !IsKnownEncounter(id));
                    RememberEncounter(id);
                    StartEncounter(encounter.Value!, credited: true);
                }
                else
                {
                    StartLocalEncounter(redelivered ? BackendErrorCode.AlreadyCompleted : encounter.Error);
                }
            }
        }

        /// <summary>Un pas de combat : le combat lui-même, puis l'avancée du cycle des groupes.</summary>
        partial void StepCombat(in PlayerInput input)
        {
            bool active = EncounterPhase == EncounterPhase.Active;
            _encounterSteps += active ? 1 : 0;
            StepFight(input, active);
            if (active)
            {
                if (!_died && _kills.Count >= _placed)
                {
                    FinishGroup(died: false);
                }
            }
            else if (EncounterPhase == EncounterPhase.Intermission)
            {
                _nextGroupSeconds -= Dt;
                if (_nextGroupSeconds <= TimeEpsilon)
                {
                    RequestEncounter();
                }
            }
            else if (EncounterPhase == EncounterPhase.Placing && --_retryIn <= 0)
            {
                PlaceGroup();
            }
        }

        partial void OnPlayerDied()
        {
            if (EncounterPhase != EncounterPhase.Active || !_credited)
            {
                // Aucun résumé ne dira cette mort au serveur : elle sera déclarée à la prochaine demande.
                StreakEndedUnknownToServer(_player.Streak.Generation);
            }

            if (EncounterPhase == EncounterPhase.Active)
            {
                FinishGroup(died: true);
            }

            // Une réponse encore attendue ne sert plus : le prochain scan refera la demande.
            _cellCall = null;
            AbandonEncounterCall();
            EncounterPhase = EncounterPhase.None;
            GroupsDestroyedInStreak = 0;
            ResetRobots();
        }

        /// <summary>ADR 0006 : une série s'est terminée sans que le serveur le sache. La fin de série
        /// est à déclarer, et les séries locales à partir de <paramref name="nextStreak"/> ne reprennent
        /// jamais ce que le serveur aurait gardé de la série close (<c>StreakScore.Reconcile</c>).</summary>
        private void StreakEndedUnknownToServer(int nextStreak)
        {
            _streakEndUndeclared = true;
            _lowerOnlyFromStreak = Math.Min(_lowerOnlyFromStreak, nextStreak);
        }

        /// <summary>Une demande en cours ne sera pas lue ; son identifiant, s'il arrive, est gardé.</summary>
        private void AbandonEncounterCall()
        {
            _abandonedEncounterCall = _encounterCall ?? _abandonedEncounterCall;
            _encounterCall = null;
        }

        private bool IsKnownEncounter(string id)
        {
            for (int i = 0; i < _knownCount; i++)
            {
                if (string.Equals(_knownEncounters[i], id, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Garde l'identifiant d'une rencontre reçue du serveur (les <see cref="MaxKnownEncounters"/> dernières).</summary>
        private void RememberEncounter(string id)
        {
            if (id.Length == 0 || IsKnownEncounter(id))
            {
                return;
            }

            _knownEncounters[_knownNext] = id;
            _knownNext = (_knownNext + 1) % MaxKnownEncounters;
            _knownCount = Math.Min(_knownCount + 1, MaxKnownEncounters);
        }

        /// <summary>Retire tous les robots. Le système est gardé, avec tous ses tampons.</summary>
        private void ResetRobots()
        {
            _robotEvents.Clear();
            _robots.Clear();
        }

        private void RequestEncounter()
        {
            if (!BackendCalls.IsOnline(_backend))
            {
                StartLocalEncounter(BackendErrorCode.Offline);
                return;
            }

            var request = new EncounterRequest
            {
                Cell = _options.Cell,
                PlayableAreaM2 = _geometry.PlayableArea,
                DeviceTier = _options.DeviceTier,
                StreakEnded = _streakEndUndeclared,
            };
            _requestDeclaresStreakEnd = _streakEndUndeclared;
            _encounterCall = BackendCalls.RequestEncounter(_backend, request, _options.CancellationToken);
            _waitedSteps = 0;
            EncounterPhase = EncounterPhase.Requesting;
        }

        /// <summary>Hors connexion ou sur erreur : même générateur que le serveur, graine tirée du hasard
        /// de la partie (63 bits), menace par défaut. Rien n'est crédité.</summary>
        private void StartLocalEncounter(BackendErrorCode reason)
        {
            LastBackendError = reason;
            Emit(new GameEvent(GameEventKind.PlayingOffline, _step, detail: (int)reason));
            ulong seed = (((ulong)_random.NextUInt() << 32) | _random.NextUInt()) >> 1;
            Encounter encounter = EncounterGenerator.Generate(
                _config,
                seed,
                _geometry.PlayableArea,
                _config.Spawn.ThreatDefaultWithoutLocation,
                Level,
                GroupsDestroyedInStreak,
                1,
                UnlockedWeapons,
                new SeededRandom(seed));
            StartEncounter(encounter, credited: false);
        }

        private void StartEncounter(Encounter encounter, bool credited)
        {
            _encounter = encounter;
            _credited = credited;
            _threat = Math.Clamp(encounter.ThreatLevel, _config.Spawn.ThreatMin, _config.Spawn.ThreatMax);
            ResetRobots();
            _encounterRandom = new SeededRandom(encounter.Seed, EncounterStream);
            _redeliveryRetries = 0;
            Wave = encounter.Wave;
            EncounterPhase = EncounterPhase.None;
            PlaceGroup();
        }

        /// <summary>Place les robots de la rencontre gardée. Si aucun n'a de point valide, le placement
        /// sera retenté ; sinon le groupe commence avec ceux qui sont apparus.</summary>
        private void PlaceGroup()
        {
            Encounter encounter = _encounter!;
            _placed = _spawner.Spawn(encounter.Robots, _pose.Position, _geometry, _encounterRandom, _robots, out int unplaced);
            UnplacedRobots = unplaced;
            if (_placed == 0)
            {
                if (EncounterPhase != EncounterPhase.Placing)
                {
                    Emit(new GameEvent(GameEventKind.NoRoomToSpawn, _step, (uint)Wave, unplaced));
                }

                EncounterPhase = EncounterPhase.Placing;
                _retryIn = _retrySteps;
                return;
            }

            UnplacedRobotsTotal += unplaced;
            _kills = new List<EncounterKill>();
            _encounterSteps = 0;
            _shots = 0;
            _damageTaken = 0;
            _predictedXp = 0;
            _recordedPoints = 0;
            _streakGeneration = _player.Streak.Generation;
            EncounterPhase = EncounterPhase.Active;
            OnGroupStarted(encounter);

            // Un groupe local apparaît après le combat du pas (ou à la fin du scan) : sans ce recalcul,
            // « à couvert » resterait vrai un pas de trop face à des robots en vue.
            RefreshCover();
            Emit(new GameEvent(GameEventKind.GroupStarted, _step, (uint)Wave, _placed, unplaced, _credited));
        }

        /// <summary>Fin du groupe : résumé, envoi si la rencontre est créditée, puis délai ou arrêt du cycle.</summary>
        private void FinishGroup(bool died)
        {
            var summary = new EncounterSummary
            {
                EncounterId = _encounter!.EncounterId,
                DurationMs = StepsToMs(_encounterSteps),
                ShotsFired = _shots,
                Kills = _kills,
                DamageTaken = _damageTaken,
                Died = died,
            };
            LastSummary = summary;
            // À la mort, la série est déjà close : son score enregistré est celui de la série finie.
            Player.StreakScore streak = _player.Streak;
            if (_credited)
            {
                var stake = new EncounterStake(
                    _predictedXp,
                    _streakGeneration,
                    _recordedPoints,
                    died ? streak.LastEndedRecordedScore : streak.RecordedScore,
                    died ? 0 : streak.Kills,
                    ++_summarySequence,
                    died);
                _lastCompletedId = summary.EncounterId;
                if (_rewardCalls.Count >= MaxPendingRewards)
                {
                    PendingReward oldest = _rewardCalls[0];
                    _rewardCalls.RemoveAt(0);
                    ApplyReward(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline), oldest.Stake);
                }

                // Toujours remis au backend, même s'il se dit hors ligne : lui seul sait s'il peut le rejouer.
                _rewardCalls.Add(new PendingReward(BackendCalls.CompleteEncounter(_backend, summary, _options.CancellationToken), stake));
            }

            Emit(new GameEvent(GameEventKind.GroupEnded, _step, (uint)Wave, _kills.Count, flag: !died));
            if (!died)
            {
                GroupsDestroyedInStreak++;
                BeginIntermission();
            }
        }

        private void BeginIntermission()
        {
            _nextGroupSeconds = EncounterGenerator.DrawNextGroupDelaySeconds(_config.Spawn, _random);
            EncounterPhase = EncounterPhase.Intermission;
        }

        partial void OnGroupStarted(Encounter encounter);

        partial void StepFight(in PlayerInput input, bool active);

        partial void RefreshCover();
    }
}
