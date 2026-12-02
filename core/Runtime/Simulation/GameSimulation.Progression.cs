using System;
using System.Collections.Generic;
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
    /// Une rencontre générée hors connexion ne rapporte aucune expérience et n'enregistre aucun score.
    /// </content>
    public sealed partial class GameSimulation
    {
        private readonly List<GameEvent> _levelEvents = new List<GameEvent>();
        private long _confirmedXp;
        private long _pendingXp;
        private bool _scoring;

        /// <summary>Niveau du joueur : celui du serveur, ou sa prédiction pendant une rencontre créditée.</summary>
        public int Level => _player.Progression.Level;

        /// <summary>Expérience totale : dernier total du serveur plus la prédiction des rencontres en attente.</summary>
        public long TotalXp => _player.Progression.TotalXp;

        /// <summary>Dernier total d'expérience confirmé par le serveur.</summary>
        public long ConfirmedXp => _confirmedXp;

        /// <summary>Armes débloquées par le niveau, dans l'ordre de <see cref="WeaponId"/> puis de déblocage.</summary>
        public IReadOnlyList<WeaponId> UnlockedWeapons => _player.Progression.UnlockedWeapons;

        /// <summary>Dernière récompense rendue par le serveur.</summary>
        public EncounterReward? LastReward { get; private set; }

        /// <summary>Dernière erreur rendue par le backend, <see cref="BackendErrorCode.None"/> s'il n'y en a pas eu.</summary>
        public BackendErrorCode LastBackendError { get; private set; }

        partial void InitProgression()
        {
            _confirmedXp = _player.Progression.TotalXp;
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
            _pendingXp = Math.Max(0, _pendingXp - stake.PredictedXp);
            if (result.IsSuccess)
            {
                EncounterReward reward = result.Value!;
                LastReward = reward;
                _confirmedXp = Math.Max(0, reward.XpTotal);
                long total = PredictedTotal();
                int level = Math.Clamp(reward.Level, 1, _player.Progression.MaxLevel);
                _player.Progression.SetConfirmed(total, _pendingXp == 0 ? level : Math.Max(level, _player.Progression.LevelForXp(total)));
                streak.Reconcile(stake.Streak, stake.RecordedScore, stake.Kills, reward.StreakScore, reward.Multiplier);
                Emit(new GameEvent(GameEventKind.RewardReceived, _step, amount: reward.Points, detail: reward.Level, flag: true));
            }
            else
            {
                LastBackendError = result.Error;
                _player.Progression.SetConfirmed(PredictedTotal());
                streak.Unrecord(stake.Streak, stake.Points);
                Emit(new GameEvent(GameEventKind.RewardReceived, _step, detail: (int)result.Error));
            }

            if (stake.Streak != streak.Generation)
            {
                LastStreakRecordedScore = streak.LastEndedRecordedScore;
            }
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
