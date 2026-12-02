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
    /// le suivant est de nouveau demandé au serveur. Les réponses aux résumés envoyés sont lues
    /// indépendamment les unes des autres, chacune avec son délai de garde ; au plus
    /// <see cref="MaxPendingRewards"/> sont attendues à la fois, la plus ancienne étant abandonnée.
    /// Le hasard d'une rencontre (placement, IA des robots) vient de sa graine, sur un flux distinct
    /// de celui qui a servi à la composer. Quand tous les robots placés sont détruits :
    /// <c>CompleteEncounterAsync</c>, délai tiré dans <c>next_group_delay_s</c>, groupe suivant.
    /// Un groupe dont aucun robot n'a pu être placé se termine tout de suite, sans résumé envoyé et
    /// sans compter dans la série ; le suivant est demandé après le même délai. À la mort du
    /// joueur, la rencontre s'arrête là : résumé envoyé avec <c>died</c>, robots retirés.
    /// </content>
    public sealed partial class GameSimulation
    {
        /// <summary>Flux du générateur d'une rencontre, distinct du flux par défaut qui la compose.</summary>
        private const ulong EncounterStream = 0x9E3779B97F4A7C15UL;

        /// <summary>Borne technique de la file des récompenses attendues. Avec un groupe toutes les
        /// 20 s au moins et un délai de garde de 10 s, elle n'en contient qu'une en pratique.</summary>
        private const int MaxPendingRewards = 4;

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

        /// <summary>Dernier résumé de rencontre construit, envoyé ou non.</summary>
        public EncounterSummary? LastSummary { get; private set; }

        private static int StepsToMs(int steps) => (int)Math.Min(int.MaxValue, (long)steps * 1000 / StepsPerSecond);

        partial void InitEncounters()
        {
            _spawner = new GroupSpawner(_config);
            _robots = new RobotSystem(_config.Robots, _robotEvents, _options.Robots);
            _threat = _config.Spawn.ThreatDefaultWithoutLocation;
            _timeoutSteps = (int)Math.Clamp(Math.Ceiling(_options.BackendTimeoutSeconds * StepsPerSecond), 1.0, int.MaxValue);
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
                    ApplyReward(BackendCalls.Unwrap(pending.Call), pending.Stake);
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

            bool waiting = _cellCall != null || _encounterCall != null;
            _waitedSteps += waiting ? 1 : 0;
            if (waiting && !(_cellCall ?? (Task)_encounterCall!).IsCompleted && _waitedSteps >= _timeoutSteps)
            {
                // Le serveur ne répond pas : ce groupe sera local, la réponse tardive ignorée.
                _cellCall = null;
                _encounterCall = null;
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
                if (encounter.IsSuccess)
                {
                    StartEncounter(encounter.Value!, credited: true);
                }
                else
                {
                    StartLocalEncounter(encounter.Error);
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
        }

        partial void OnPlayerDied()
        {
            if (EncounterPhase == EncounterPhase.Active)
            {
                FinishGroup(died: true);
            }

            // Une réponse encore attendue ne sert plus : le prochain scan refera la demande.
            _cellCall = null;
            _encounterCall = null;
            EncounterPhase = EncounterPhase.None;
            GroupsDestroyedInStreak = 0;
            ResetRobots();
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
            };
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
            _placed = _spawner.Spawn(encounter.Robots, _pose.Position, _geometry, _encounterRandom, _robots, out int unplaced);
            UnplacedRobots = unplaced;
            UnplacedRobotsTotal += unplaced;
            _kills = new List<EncounterKill>();
            _encounterSteps = 0;
            _shots = 0;
            _damageTaken = 0;
            _predictedXp = 0;
            _recordedPoints = 0;
            _streakGeneration = _player.Streak.Generation;
            Wave = encounter.Wave;
            EncounterPhase = EncounterPhase.Active;
            OnGroupStarted(encounter);

            // Un groupe local apparaît après le combat du pas (ou à la fin du scan) : sans ce recalcul,
            // « à couvert » resterait vrai un pas de trop face à des robots en vue.
            RefreshCover();
            Emit(new GameEvent(GameEventKind.GroupStarted, _step, (uint)Wave, _placed, unplaced, credited));
            if (_placed == 0)
            {
                Emit(new GameEvent(GameEventKind.GroupEnded, _step, (uint)Wave));
                BeginIntermission();
            }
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
            var stake = new EncounterStake(
                _predictedXp, _streakGeneration, _recordedPoints, died ? streak.LastEndedRecordedScore : streak.RecordedScore, died ? 0 : streak.Kills);
            if (_credited && BackendCalls.IsOnline(_backend))
            {
                if (_rewardCalls.Count >= MaxPendingRewards)
                {
                    PendingReward oldest = _rewardCalls[0];
                    _rewardCalls.RemoveAt(0);
                    ApplyReward(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline), oldest.Stake);
                }

                _rewardCalls.Add(new PendingReward(BackendCalls.CompleteEncounter(_backend, summary, _options.CancellationToken), stake));
            }
            else if (_credited)
            {
                // Connexion perdue avant la fin du groupe : rien n'est envoyé, rien n'est enregistré.
                ApplyReward(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline), stake);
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
