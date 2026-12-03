using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Boucle de simulation du jeu solo, à pas fixe de 30 Hz (docs/spec.md, sections 2, 4 et 5) :
    /// scan, combat, pauses de sécurité, mort et récupération, cycle des groupes de robots.
    /// </summary>
    /// <remarks>
    /// <para>Déterminisme : aucune horloge système, aucune E/S, aucun thread. Le temps n'avance que
    /// par <see cref="Step"/> ; le hasard vient du générateur fourni et de la graine de chaque
    /// rencontre ; la pose et la géométrie sont lues au début du pas. Les appels au backend rendent
    /// des tâches que la simulation n'attend jamais : elle ne regarde si une tâche est terminée
    /// qu'au début d'un pas hors pause, et applique alors son résultat. Une même graine, les mêmes
    /// entrées et des réponses observées aux mêmes pas donnent donc le même état, pas à pas.
    /// Aucune exception du backend ne sort de <see cref="Step"/> ni d'<see cref="Advance"/> : un appel
    /// qui lève, rend <c>null</c> ou une tâche en échec devient une erreur, et une réponse réussie mais
    /// mal formée (rencontre sans robot, élément <c>null</c>, type hors énumération, identifiant vide ;
    /// récompense aux valeurs aberrantes) est refusée avant usage (<c>ResponseValidation</c>). Un appel
    /// sans réponse est abandonné après <see cref="GameSimulationOptions.BackendTimeoutSeconds"/>
    /// (compté en pas). Dans tous ces cas le jeu continue en local.</para>
    /// <para>Ordre d'un pas : (1) pauses de sécurité ; en pause, rien n'avance sauf la minuterie de
    /// récupération (règle de <c>Game.Core.Player</c>), et le pas qui reprend ne simule rien ;
    /// (2) réponses du backend ; (3) selon l'état : scan, combat (ordre détaillé dans
    /// <c>GameSimulation.Combat.cs</c>) ou récupération ; (4) rappel de pause.</para>
    /// <para>Une instance ne sert qu'à un fil à la fois. Une fois ses tampons à leur taille, un pas
    /// sans événement n'alloue rien dans la simulation, sauf la demande de rencontre qu'il envoie
    /// (<see cref="EncounterRequest"/>, quelques dizaines d'octets) et, la première fois qu'un chemin
    /// de robot dépasse la plus longue longueur déjà atteinte, la croissance de sa liste. Ce
    /// qu'allouent la géométrie et le backend pendant leurs appels n'en fait pas partie : un backend
    /// qui répond pendant l'appel (comme <c>FakeBackend</c>, qui compose la rencontre) alloue alors
    /// dans le pas de la simulation.</para>
    /// </remarks>
    public sealed partial class GameSimulation
    {
        /// <summary>Fréquence de la simulation (section 4, « Assemblies »).</summary>
        public const int StepsPerSecond = 30;

        /// <summary>Durée d'un pas, en secondes.</summary>
        public const double StepSeconds = 1.0 / StepsPerSecond;

        private const float Dt = 1f / StepsPerSecond;

        // Tolérances numériques sur des sommes de pas, pas des réglages.
        private const float TimeEpsilon = 1e-4f;
        private const double AccumulatorEpsilon = 1e-9;

        private readonly BalanceConfig _config;
        private readonly IWorldGeometry _geometry;
        private readonly IPlayerPose _pose;
        private readonly IRandom _random;
        private readonly IBackend _backend;
        private readonly GameSimulationOptions _options;
        private readonly SafetySession _safety;
        private readonly TierDConfig? _tierD;
        private readonly GameEventLog _events = new GameEventLog();
        private readonly PlayerCombatState _player;
        private GameState _phase = GameState.Scanning;
        private uint _step;
        private long _playSteps;
        private double _accumulator;
        private PlayerInput _latched;
        private float _scanSeconds;
        private bool _scanHinted;
        private bool _died;
        private bool _recovered;

        /// <param name="config">Réglages de <c>balance/</c>.</param>
        /// <param name="geometry">Géométrie du monde réel.</param>
        /// <param name="pose">Pose de la caméra du joueur.</param>
        /// <param name="random">Hasard de la partie : dispersion des tirs, objets, délais, graines des
        /// rencontres générées hors connexion.</param>
        /// <param name="backend">Accès au serveur.</param>
        /// <param name="options">Paramètres techniques ; <c>null</c> pour les valeurs par défaut.</param>
        public GameSimulation(
            BalanceConfig config,
            IWorldGeometry geometry,
            IPlayerPose pose,
            IRandom random,
            IBackend backend,
            GameSimulationOptions? options = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _pose = pose ?? throw new ArgumentNullException(nameof(pose));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _options = options ?? new GameSimulationOptions();
            if (_options.MaxStepsPerAdvance < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Il faut au moins un pas par appel.");
            }

            if (!(_options.BackendTimeoutSeconds > 0.0) || double.IsPositiveInfinity(_options.BackendTimeoutSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Le délai de garde du backend doit être positif et fini.");
            }

            if (!(_options.SpawnRetrySeconds > 0.0) || double.IsPositiveInfinity(_options.SpawnRetrySeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Le délai entre deux placements doit être positif et fini.");
            }

            if (_options.DeviceTier == DeviceTier.D)
            {
                _tierD = config.TierD ?? throw new ArgumentException(
                    "Le niveau D demande les réglages de tier_d.json (BalanceConfig.WithTierD).", nameof(config));
            }

            _safety = new SafetySession(config.Safety, settleSeconds: 0f, _tierD);
            _player = new PlayerCombatState(config, inSquad: false, _options.TotalXp, _options.BestStreakScore);
            _player.Health.Changed += OnLifeChanged;
            _player.StreakEnded += OnStreakEnded;
            InitProgression();
            InitEncounters();
            InitCombat();
        }

        /// <summary>Même simulation, avec un générateur <see cref="SeededRandom"/> issu de <paramref name="seed"/>.</summary>
        public GameSimulation(
            BalanceConfig config,
            IWorldGeometry geometry,
            IPlayerPose pose,
            ulong seed,
            IBackend backend,
            GameSimulationOptions? options = null)
            : this(config, geometry, pose, new SeededRandom(seed), backend, options)
        {
        }

        /// <summary>État du jeu ; <see cref="GameState.Paused"/> masque l'état en cours, lisible dans <see cref="Phase"/>.</summary>
        public GameState State => _safety.IsPaused ? GameState.Paused : _phase;

        /// <summary>Surface jouable déclarée au serveur et au générateur local : celle de la géométrie, ou
        /// <c>tier_d.playable_area_m2</c> au niveau D (ADR 0016, point 5).</summary>
        public float PlayableArea => _tierD?.PlayableAreaSquareMeters ?? _geometry.PlayableArea;

        /// <summary>
        /// Niveau D (ADR 0016, point 10) : vrai tant que la détection de marche de l'appli (écart-type de
        /// l'accélération sur <c>tier_d.motion_pause.window_s</c> au-dessus de <c>accel_std_mps2</c>) signale
        /// du mouvement. Lu au début de chaque pas : met en pause aussitôt (raison <see cref="PauseReason.Speed"/>),
        /// et la reprise n'est acceptée qu'après <c>motion_pause.still_s</c> sans mouvement. Ignoré aux niveaux A, B, C.
        /// </summary>
        public bool MotionDetected { get; set; }

        /// <summary>État sous la pause : scan, combat ou récupération.</summary>
        public GameState Phase => _phase;

        public PauseReason PauseReason => _safety.Reason;

        /// <summary>Nombre de pas exécutés, pauses comprises.</summary>
        public uint StepCount => _step;

        /// <summary>Temps de jeu simulé hors pause, en secondes.</summary>
        public double PlaySeconds => _playSteps * StepSeconds;

        /// <summary>Durée du scan en cours, en secondes.</summary>
        public float ScanSeconds => _scanSeconds;

        /// <summary>Vie entière, de 0 à <see cref="MaxHealth"/>.</summary>
        public int Health => _player.Health.HealthPoints;

        /// <summary>Vie exacte, fraction de régénération comprise.</summary>
        public float HealthExact => _player.Health.Health;

        public int MaxHealth => _player.Health.MaxHealth;

        /// <summary>Secondes de récupération restantes, zéro hors récupération.</summary>
        public float RecoverySecondsRemaining => _player.Health.StatusSecondsRemaining;

        /// <summary>Score de la série en cours, tel qu'il est affiché : hors connexion compris.</summary>
        public long StreakScore => _player.Streak.Score;

        /// <summary>Part de <see cref="StreakScore"/> marquée dans des rencontres créditées par le serveur.
        /// Inférieure à <see cref="StreakScore"/> : une partie du score affiché ne sera pas enregistrée.</summary>
        public long RecordedStreakScore => _player.Streak.RecordedScore;

        /// <summary>Multiplicateur appliqué au prochain robot détruit.</summary>
        public float Multiplier => _player.Streak.Multiplier;

        public int StreakKills => _player.Streak.Kills;

        /// <summary>Meilleur score de série CONFIRMÉ par le serveur : celui du profil, ou le plus haut score
        /// de série rendu par une récompense acceptée (<c>EncounterReward.StreakScore</c>). Il ne monte que
        /// sur une réponse acceptée : une série jouée hors connexion, refusée, ou dont aucune réponse n'est
        /// arrivée ne le change pas (annexe A : seules les rencontres validées par le serveur comptent).</summary>
        public long BestStreakScore => _confirmedBestStreak;

        /// <summary>Meilleur score de série PRÉDIT : <see cref="BestStreakScore"/> ou plus, en comptant les
        /// rencontres créditées dont la réponse n'est pas encore arrivée ou s'est perdue. Revu à la baisse
        /// quand le serveur refuse une rencontre ; ce n'est pas un record tant qu'il dépasse
        /// <see cref="BestStreakScore"/>.</summary>
        public long PredictedBestStreakScore => Math.Max(_confirmedBestStreak, _player.Streak.BestScore);

        /// <summary>Part CONFIRMÉE de la série en cours : plus haut score de série rendu par une récompense
        /// acceptée pour une rencontre de cette série. <see cref="RecordedStreakScore"/> en est la prédiction.</summary>
        public long ConfirmedStreakScore => _confirmedStreakScore;

        /// <summary>Score affiché de la dernière série terminée par une mort.</summary>
        public long LastStreakScore { get; private set; }

        /// <summary>Part CONFIRMÉE par le serveur de <see cref="LastStreakScore"/> : ce que valait
        /// <see cref="ConfirmedStreakScore"/> à la mort, relevé par les récompenses acceptées qui arrivent
        /// ensuite pour cette série (celle du résumé qui porte la mort en tête). Zéro pour une série jouée
        /// hors connexion, ou dont aucun résumé n'a été accepté.</summary>
        public long LastStreakRecordedScore { get; private set; }

        /// <summary>Part PRÉDITE comme enregistrée de <see cref="LastStreakScore"/> : points marqués dans des
        /// rencontres créditées, moins ceux que le serveur a refusés. C'est elle que porte l'événement
        /// <see cref="GameEventKind.PlayerDied"/>.</summary>
        public long PredictedLastStreakRecordedScore => _predictedLastStreakRecorded;

        /// <summary>Meilleur score de série CONFIRMÉ avant la dernière série terminée par une mort : relevé
        /// à la fin de cette série, puis par les récompenses acceptées qui arrivent ensuite pour des
        /// séries plus anciennes, ou qui montrent que le serveur avait recommencé sa série en cours de
        /// route (la part d'avant compte alors comme une série antérieure).</summary>
        public long BestStreakScoreBeforeLastStreak { get; private set; }

        /// <summary>
        /// Record de la dernière série terminée par une mort, prudent : il n'est annoncé que si le serveur
        /// a accepté tout ce qu'il a répondu pour cette série depuis la mort. <see cref="StreakRecordState.None"/>
        /// dès qu'une de ces réponses est un refus ou une erreur. Sinon, tant qu'une réponse à un résumé de
        /// cette série est attendue, ou perdue sans qu'une récompense plus récente l'ait remplacée :
        /// <see cref="StreakRecordState.Pending"/> si sa part prédite ou confirmée dépasse
        /// <see cref="BestStreakScoreBeforeLastStreak"/>. Ensuite : <see cref="StreakRecordState.Confirmed"/>
        /// si sa part confirmée (<see cref="LastStreakRecordedScore"/>) le dépasse. Calculé à la lecture,
        /// sans allocation.
        /// </summary>
        public StreakRecordState LastStreakRecord
        {
            get
            {
                if (_lastStreakDenied)
                {
                    return StreakRecordState.None;
                }

                if (AwaitsStakeOfStreak(_player.Streak.Generation - 1))
                {
                    return Math.Max(_predictedLastStreakRecorded, LastStreakRecordedScore) > BestStreakScoreBeforeLastStreak
                        ? StreakRecordState.Pending
                        : StreakRecordState.None;
                }

                return LastStreakRecordedScore > BestStreakScoreBeforeLastStreak ? StreakRecordState.Confirmed : StreakRecordState.None;
            }
        }

        /// <summary>Événements de jeu en attente, du plus ancien au plus récent. L'appelant les lit
        /// puis appelle <see cref="ClearEvents"/>.</summary>
        public IReadOnlyList<GameEvent> Events => _events.Pending;

        /// <summary>Événements perdus parce que la file n'a pas été vidée à temps.</summary>
        public int DroppedEventCount => _events.Dropped;

        public void ClearEvents() => _events.Clear();

        /// <summary>
        /// Avance du temps réel écoulé : accumule <paramref name="deltaSeconds"/> et exécute autant de
        /// pas de 1/30 s que le cumul en contient, dans la limite de
        /// <see cref="GameSimulationOptions.MaxStepsPerAdvance"/> (le temps en trop est alors abandonné).
        /// Les états tenus de <paramref name="input"/> valent pour tous les pas de l'appel ; ses fronts
        /// (appui, rechargement, changement d'arme, reprise) ne valent que pour le premier, et sont
        /// gardés pour l'appel suivant si celui-ci n'exécute aucun pas.
        /// </summary>
        /// <returns>Nombre de pas exécutés.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="deltaSeconds"/> négatif, infini ou NaN.</exception>
        public int Advance(double deltaSeconds, in PlayerInput input)
        {
            if (!(deltaSeconds >= 0.0) || double.IsPositiveInfinity(deltaSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "Durée invalide.");
            }

            _accumulator += deltaSeconds;
            PlayerInput merged = input.WithEdgesOf(_latched);
            int steps = 0;
            while (_accumulator >= StepSeconds - AccumulatorEpsilon && steps < _options.MaxStepsPerAdvance)
            {
                _accumulator = Math.Max(0.0, _accumulator - StepSeconds);
                Step(steps == 0 ? merged : merged.WithoutEdges());
                steps++;
            }

            if (_accumulator >= StepSeconds)
            {
                _accumulator = 0.0;
            }

            _latched = steps == 0 ? merged : default;
            return steps;
        }

        /// <summary>Exécute exactement un pas de 1/30 s avec cette entrée.</summary>
        public void Step(in PlayerInput input)
        {
            _step++;
            bool wasPaused = _safety.IsPaused;
            SafetyEvents safety = _safety.Update(_pose, Dt, input.Resume, MotionDetected);
            bool changed = (safety & (SafetyEvents.Paused | SafetyEvents.Resumed)) != 0;
            if (changed)
            {
                _player.Health.SetPaused(!wasPaused);
                Emit(wasPaused
                    ? new GameEvent(GameEventKind.Resumed, _step)
                    : new GameEvent(GameEventKind.Paused, _step, detail: (int)_safety.Reason));
            }

            if (changed || wasPaused)
            {
                if (_phase == GameState.Recovering)
                {
                    StepRecovery();
                }

                return;
            }

            _playSteps++;
            PollBackend();
            switch (_phase)
            {
                case GameState.Scanning:
                    StepScan();
                    break;
                case GameState.Combat:
                    StepCombat(input);
                    if (_died)
                    {
                        _died = false;
                        _phase = GameState.Recovering;
                        OnPlayerDied();
                        int score = (int)Math.Min(int.MaxValue, LastStreakScore);
                        int recorded = (int)Math.Min(int.MaxValue, _predictedLastStreakRecorded);
                        Emit(new GameEvent(GameEventKind.PlayerDied, _step, amount: score, detail: recorded, flag: _predictedLastStreakRecorded < LastStreakScore));
                    }

                    break;
                default:
                    StepRecovery();
                    break;
            }

            if ((safety & SafetyEvents.BreakReminder) != 0)
            {
                // Rappel après chaque tranche de jeu hors pause ; une pause ne remet pas le compte à zéro.
                Emit(new GameEvent(GameEventKind.BreakReminder, _step, amount: _safety.BreakReminderMinutes));
            }
        }

        /// <summary>Scan (annexe A, « Scan initial ») : il se termine dès que l'aire de sol détectée
        /// et la durée minimale sont atteintes ; le conseil est émis une fois par scan.</summary>
        private void StepScan()
        {
            SpawnConfig spawn = _config.Spawn;
            _scanSeconds += Dt;
            if (_scanSeconds >= spawn.ScanMinDurationSeconds - TimeEpsilon
                && _geometry.DetectedFloorArea >= spawn.ScanMinFloorAreaSquareMeters)
            {
                _phase = GameState.Combat;
                Emit(new GameEvent(GameEventKind.ScanCompleted, _step));
                OnScanCompleted();
            }
            else if (!_scanHinted && _scanSeconds >= spawn.ScanHintAfterSeconds - TimeEpsilon)
            {
                _scanHinted = true;
                Emit(new GameEvent(GameEventKind.ScanHint, _step));
            }
        }

        /// <summary>Récupération après une mort en solo : à la fin, vie pleine et retour au scan.</summary>
        private void StepRecovery()
        {
            _player.Health.Tick(Dt, inCover: true);
            if (_recovered)
            {
                _recovered = false;
                _phase = GameState.Scanning;
                _scanSeconds = 0f;
                _scanHinted = false;
                Emit(new GameEvent(GameEventKind.PlayerRecovered, _step));
            }
        }

        private void OnLifeChanged(PlayerLifeEvent change)
        {
            _died |= change == PlayerLifeEvent.Died;
            _recovered |= change == PlayerLifeEvent.Recovered;
        }

        private void OnStreakEnded(long score)
        {
            LastStreakScore = score;
            _predictedLastStreakRecorded = _player.Streak.LastEndedRecordedScore;
            LastStreakRecordedScore = _confirmedStreakScore;
            _confirmedStreakScore = 0;
            BestStreakScoreBeforeLastStreak = _bestBeforeCurrentStreak;
            _bestBeforeCurrentStreak = _confirmedBestStreak;
            _lastStreakDenied = false;
        }

        private void Emit(in GameEvent gameEvent) => _events.Add(gameEvent);

        partial void InitProgression();

        partial void InitEncounters();

        partial void InitCombat();

        partial void PollBackend();

        partial void OnScanCompleted();

        partial void StepCombat(in PlayerInput input);

        partial void OnPlayerDied();
    }
}
