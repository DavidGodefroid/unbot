using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Player;

namespace Game.Core.Simulation
{
    /// <content>
    /// Expérience, niveau et déblocages : une seule source, la <see cref="Progression"/> du joueur
    /// (<c>PlayerCombatState</c>). Le serveur fait foi : pendant une rencontre créditée, chaque robot
    /// détruit y ajoute une prédiction, pour que niveau et déblocages s'affichent sans attendre ; la
    /// simulation ne garde que deux compteurs, le dernier total confirmé et ce qui est encore prédit.
    /// À la réponse du serveur, la prédiction de cette rencontre est retirée et remplacée par son
    /// total ; son niveau est pris tel quel quand plus rien n'est en attente, sinon le plus haut entre
    /// le sien et celui du total prédit. Un refus retire la prédiction sans rien à la place. Le score
    /// de série et le multiplicateur sont réconciliés de la même façon (<c>StreakScore.Reconcile</c>).
    /// Le meilleur score et la part enregistrée d'une série exposés comme confirmés ne suivent que les
    /// récompenses acceptées (<c>ConfirmStreak</c>) ; leur prédiction est exposée à part.
    /// Une rencontre générée hors connexion ne rapporte aucune expérience et n'enregistre aucun score.
    /// </content>
    public sealed partial class GameSimulation
    {
        private readonly List<GameEvent> _levelEvents = new List<GameEvent>();
        /// <summary>Borne technique des rencontres gardées « non confirmées ».</summary>
        private const int MaxUnconfirmed = 8;

        private readonly List<EncounterStake> _unconfirmed = new List<EncounterStake>();
        private long _confirmedXp;
        private long _pendingXp;
        private int _confirmedSequence;
        private bool _scoring;
        private long _confirmedBestStreak;
        private long _confirmedStreakScore;
        private long _predictedLastStreakRecorded;
        private long _bestBeforeCurrentStreak;
        private int _confirmedSequenceStreak = -1;
        private Task<BackendResult<PlayerProfile>>? _profileCall;
        private int _profileWaitedSteps;
        private bool _lastStreakDenied;

        /// <summary>Niveau du joueur : celui du serveur, ou sa prédiction pendant une rencontre créditée.</summary>
        public int Level => _player.Progression.Level;

        /// <summary>Expérience totale : dernier total du serveur plus la prédiction des rencontres en attente.</summary>
        public long TotalXp => _player.Progression.TotalXp;

        /// <summary>Dernier total d'expérience confirmé par le serveur.</summary>
        public long ConfirmedXp => _confirmedXp;

        /// <summary>Armes débloquées par le niveau, dans l'ordre de <see cref="WeaponId"/> puis de déblocage.</summary>
        public IReadOnlyList<WeaponId> UnlockedWeapons => _player.Progression.UnlockedWeapons;

        /// <summary>
        /// Expérience prédite de rencontres créditées dont le résumé a été remis au backend sans que le
        /// serveur l'ait encore confirmé (réponse <c>Offline</c> ou absente). Comprise dans
        /// <see cref="TotalXp"/> ; la première récompense reçue ensuite la remplace par le total du serveur.
        /// </summary>
        public long UnconfirmedXp { get; private set; }

        /// <summary>Dernière récompense rendue par le serveur.</summary>
        public EncounterReward? LastReward { get; private set; }

        /// <summary>Dernière erreur rendue par le backend, <see cref="BackendErrorCode.None"/> s'il n'y en a pas eu.</summary>
        public BackendErrorCode LastBackendError { get; private set; }

        partial void InitProgression()
        {
            _confirmedXp = _player.Progression.TotalXp;
            _confirmedBestStreak = _player.Streak.BestScore;
            _bestBeforeCurrentStreak = _confirmedBestStreak;
            _player.Progression.LevelReached += OnLevelReached;
            _player.Progression.WeaponUnlocked += OnWeaponUnlocked;
        }

        /// <summary>Un robot est détruit : points de série, et expérience prédite si la rencontre est
        /// créditée. Les niveaux gagnés sont annoncés par <see cref="FlushLevelEvents"/>, que l'appelant
        /// lance après avoir émis la destruction du robot.</summary>
        /// <returns>Points marqués.</returns>
        private int ScoreRobot(RobotType type)
        {
            long before = TotalXp;
            _scoring = true;
            int points = _player.RobotDestroyed(type, _credited);
            _scoring = false;
            long gained = TotalXp - before;
            _predictedXp += gained;
            _pendingXp += gained;
            _recordedPoints += _credited ? points : 0;
            return points;
        }

        /// <summary>Réponse du serveur à un résumé : sa récompense remplace ce que la rencontre avait
        /// compté d'avance (expérience, niveau, score de série, multiplicateur) ; un refus le retire.</summary>
        private void ApplyReward(in BackendResult<EncounterReward> result, in EncounterStake stake)
        {
            StreakScore streak = _player.Streak;

            // Réponse à un résumé de la série qui vient de finir, qui n'est ni une acceptation ni une
            // absence de réponse : son record ne sera pas annoncé (LastStreakRecord).
            _lastStreakDenied |= !result.IsSuccess && result.Error != BackendErrorCode.Offline && stake.Streak == streak.Generation - 1;
            if (!result.IsSuccess && result.Error == BackendErrorCode.Offline && stake.Sequence > _confirmedSequence)
            {
                // Le backend n'a pas pu joindre le serveur : la prédiction reste, marquée non confirmée.
                LastBackendError = result.Error;
                if (_unconfirmed.Count >= MaxUnconfirmed)
                {
                    Retract(_unconfirmed[0]);
                    _unconfirmed.RemoveAt(0);
                }

                _unconfirmed.Add(stake);
                UnconfirmedXp += stake.PredictedXp;
                if (stake.Died)
                {
                    // Le serveur n'a peut-être pas reçu la mort : elle sera déclarée à la prochaine demande.
                    StreakEndedUnknownToServer(stake.Streak + 1, stake.Sequence);
                }

                Emit(new GameEvent(GameEventKind.RewardReceived, _step, detail: (int)result.Error));
                return;
            }

            _pendingXp = Math.Max(0, _pendingXp - stake.PredictedXp);
            if (stake.Sequence < _confirmedSequence)
            {
                // Réponse plus ancienne qu'une récompense déjà appliquée : celle-ci a réglé expérience et
                // série au moment où le serveur l'a jugée. Le total du serveur ne décroît jamais ; rien
                // d'autre n'est repris, pour ne pas corriger deux fois la série.
                ApplyStaleReward(result, stake);
            }
            else if (result.IsSuccess)
            {
                // Le total du serveur fait foi : il comprend, ou non, les rencontres restées non confirmées
                // avant celle-ci. Leur expérience prédite est retirée, comme celle des résumés plus anciens
                // dont la réponse est encore attendue ; leurs points de série sont corrigés par l'écart
                // avec le score du serveur (Reconcile).
                _confirmedSequence = stake.Sequence;
                if (_unconfirmed.Count > 0)
                {
                    // Retour en ligne après des réponses perdues : le serveur a pu accepter ces résumés
                    // (rejoués par le backend). Son profil dit le meilleur score qu'il a enregistré.
                    ReloadProfile();
                }

                for (int i = _unconfirmed.Count - 1; i >= 0; i--)
                {
                    if (_unconfirmed[i].Sequence < stake.Sequence)
                    {
                        _pendingXp = Math.Max(0, _pendingXp - _unconfirmed[i].PredictedXp);
                        UnconfirmedXp -= _unconfirmed[i].PredictedXp;
                        _unconfirmed.RemoveAt(i);
                    }
                }

                for (int i = 0; i < _rewardCalls.Count; i++)
                {
                    if (_rewardCalls[i].Stake.Sequence < stake.Sequence)
                    {
                        _pendingXp = Math.Max(0, _pendingXp - _rewardCalls[i].Stake.PredictedXp);
                        _rewardCalls[i] = _rewardCalls[i].Settled();
                    }
                }

                EncounterReward reward = result.Value!;
                LastReward = reward;
                _confirmedXp = Math.Max(_confirmedXp, reward.XpTotal);
                long total = PredictedTotal();
                int level = Math.Clamp(reward.Level, 1, _player.Progression.MaxLevel);
                CheckDeclaration(stake, reward.StreakScore);
                bool lowerOnly = IsLowerOnly(stake);
                _player.Progression.SetConfirmed(total, _pendingXp == 0 ? level : Math.Max(level, _player.Progression.LevelForXp(total)));
                streak.Reconcile(stake.Streak, stake.RecordedScore, stake.Kills, reward.StreakScore, reward.Multiplier, lowerOnly);
                ConfirmStreak(stake, reward.StreakScore, lowerOnly, latest: true);
                _confirmedSequenceStreak = stake.Streak;
                Emit(new GameEvent(GameEventKind.RewardReceived, _step, amount: reward.Points, detail: reward.Level, flag: true));
            }
            else
            {
                LastBackendError = result.Error;
                _player.Progression.SetConfirmed(PredictedTotal());
                streak.Unrecord(stake.Streak, stake.Points);
                if (result.Error == BackendErrorCode.Unknown)
                {
                    UnrecordedSinceDeclaration(stake);
                }

                if (stake.Died && result.Error == BackendErrorCode.Unknown)
                {
                    // Erreur hors contrat : rien ne dit que le serveur a appris la mort.
                    StreakEndedUnknownToServer(stake.Streak + 1, stake.Sequence);
                }

                Emit(new GameEvent(GameEventKind.RewardReceived, _step, detail: (int)result.Error));
            }

            if (stake.Streak != streak.Generation)
            {
                _predictedLastStreakRecorded = streak.LastEndedRecordedScore;
            }
        }

        /// <summary>
        /// Récompense acceptée : son score de série est confirmé. Il fixe la part confirmée de la série
        /// où la rencontre a été jouée (en cours, ou celle qui vient de finir) et relève le meilleur score
        /// confirmé, qui ne baisse jamais : un refus ultérieur ne retire pas au serveur un score qu'il a
        /// déjà validé. Quand la série du serveur peut contenir une part antérieure à une mort qu'il n'a
        /// pas apprise (<paramref name="lowerOnly"/>, ADR 0006), le score retenu ne dépasse pas ce que la
        /// série locale comptait comme enregistré à la fin de la rencontre, et la part confirmée ne fait
        /// que monter. Sinon, la réponse la plus récente (<paramref name="latest"/>) fait foi : un score
        /// plus bas que la part confirmée dit que le serveur a recommencé sa série (refus
        /// <c>IMPLAUSIBLE</c>, docs/rpc.md) ; l'ancienne part compte alors comme une série antérieure.
        /// Une réponse plus ancienne qu'une récompense déjà appliquée pour la même série ne la change pas.
        /// </summary>
        private void ConfirmStreak(in EncounterStake stake, long serverScore, bool lowerOnly, bool latest)
        {
            long score = Math.Max(0, lowerOnly ? Math.Min(serverScore, stake.RecordedScore) : serverScore);
            int generation = _player.Streak.Generation;
            bool replaces = latest && !lowerOnly;
            if (latest || stake.Streak != _confirmedSequenceStreak)
            {
                if (stake.Streak == generation)
                {
                    _bestBeforeCurrentStreak = replaces && score < _confirmedStreakScore
                        ? Math.Max(_bestBeforeCurrentStreak, _confirmedStreakScore)
                        : _bestBeforeCurrentStreak;
                    _confirmedStreakScore = replaces ? score : Math.Max(_confirmedStreakScore, score);
                }
                else if (stake.Streak == generation - 1)
                {
                    BestStreakScoreBeforeLastStreak = replaces && score < LastStreakRecordedScore
                        ? Math.Max(BestStreakScoreBeforeLastStreak, LastStreakRecordedScore)
                        : BestStreakScoreBeforeLastStreak;
                    LastStreakRecordedScore = replaces ? score : Math.Max(LastStreakRecordedScore, score);
                }
            }

            if (stake.Streak < generation)
            {
                _bestBeforeCurrentStreak = Math.Max(_bestBeforeCurrentStreak, score);
            }

            if (stake.Streak < generation - 1)
            {
                BestStreakScoreBeforeLastStreak = Math.Max(BestStreakScoreBeforeLastStreak, score);
            }

            _confirmedBestStreak = Math.Max(_confirmedBestStreak, score);
        }

        /// <summary>Demande le profil au serveur, s'il n'est pas déjà demandé.</summary>
        private void ReloadProfile()
        {
            if (_profileCall == null)
            {
                _profileCall = BackendCalls.GetProfile(_backend, _options.CancellationToken);
                _profileWaitedSteps = 0;
            }
        }

        /// <summary>Profil rechargé : son <c>best_streak</c> est un score que le serveur a validé. Il relève
        /// le meilleur score confirmé, sans être attribué à une série : il peut venir de la série en cours.
        /// Sans réponse dans le délai de garde, ou sur erreur, rien ne change.</summary>
        private void PollProfile()
        {
            if (_profileCall == null)
            {
                return;
            }

            if (_profileCall.IsCompleted)
            {
                BackendResult<PlayerProfile> profile = BackendCalls.Unwrap(_profileCall);
                _profileCall = null;
                if (profile.IsSuccess)
                {
                    _confirmedBestStreak = Math.Max(_confirmedBestStreak, profile.Value!.BestStreak);
                }
            }
            else if (++_profileWaitedSteps >= _timeoutSteps)
            {
                _profileCall = null;
            }
        }

        /// <summary>Réponse à un résumé plus ancien que la dernière récompense appliquée.</summary>
        private void ApplyStaleReward(in BackendResult<EncounterReward> result, in EncounterStake stake)
        {
            if (result.IsSuccess)
            {
                _confirmedXp = Math.Max(_confirmedXp, result.Value!.XpTotal);
                long total = PredictedTotal();
                _player.Progression.SetConfirmed(total, Math.Max(_player.Progression.Level, _player.Progression.LevelForXp(total)));
                ConfirmStreak(stake, result.Value.StreakScore, IsLowerOnly(stake), latest: false);
                Emit(new GameEvent(GameEventKind.RewardReceived, _step, amount: result.Value.Points, detail: result.Value.Level, flag: true));
                return;
            }

            LastBackendError = result.Error;
            _player.Progression.SetConfirmed(PredictedTotal(), _player.Progression.Level);
            if (stake.Died && (result.Error == BackendErrorCode.Unknown || result.Error == BackendErrorCode.Offline))
            {
                StreakEndedUnknownToServer(stake.Streak + 1, stake.Sequence);
            }

            Emit(new GameEvent(GameEventKind.RewardReceived, _step, detail: (int)result.Error));
        }

        /// <summary>Abandonne une rencontre non confirmée : sa prédiction et ses points de série sont retirés.</summary>
        private void Retract(in EncounterStake stake)
        {
            _pendingXp = Math.Max(0, _pendingXp - stake.PredictedXp);
            UnconfirmedXp -= stake.PredictedXp;
            _player.Progression.SetConfirmed(PredictedTotal());
            _player.Streak.Unrecord(stake.Streak, stake.Points);
        }

        private long PredictedTotal()
        {
            return _confirmedXp > long.MaxValue - _pendingXp ? long.MaxValue : _confirmedXp + _pendingXp;
        }

        private void FlushLevelEvents()
        {
            for (int i = 0; i < _levelEvents.Count; i++)
            {
                Emit(_levelEvents[i]);
            }

            _levelEvents.Clear();
        }

        private void OnLevelReached(int level)
        {
            Announce(new GameEvent(GameEventKind.LevelUp, _step, amount: level));
            OnLevelGained(level);
        }

        private void OnWeaponUnlocked(WeaponId weapon) => Announce(new GameEvent(GameEventKind.WeaponUnlocked, _step, weapon: weapon));

        private void Announce(in GameEvent gameEvent)
        {
            if (_scoring)
            {
                _levelEvents.Add(gameEvent);
            }
            else
            {
                Emit(gameEvent);
            }
        }

        partial void OnLevelGained(int level);
    }
}
