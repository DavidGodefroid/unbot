using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <content>
    /// Expérience, niveau et déblocages. La récompense du serveur fait foi (<see cref="ProgressionLedger"/>) :
    /// l'expérience n'est prédite localement que pour une rencontre délivrée par le serveur, et sa
    /// réponse la remplace ou la retire. Une rencontre générée hors connexion ne rapporte aucune
    /// expérience et n'enregistre aucun score. La série et le score affichés (<c>StreakScore</c>,
    /// <c>Multiplier</c>) restent ceux du calcul local, y compris hors connexion ; la part enregistrée
    /// est dans <see cref="RecordedStreakScore"/>, et un refus du serveur la retire.
    /// </content>
    public sealed partial class GameSimulation
    {
        private readonly List<WeaponId> _unlocked = new List<WeaponId>();
        private ProgressionLedger _ledger = null!;
        private int _announcedLevel;

        /// <summary>Niveau du joueur : celui du serveur, ou sa prédiction pendant une rencontre créditée.</summary>
        public int Level => _ledger.Level;

        /// <summary>Expérience totale : dernier total du serveur plus la prédiction des rencontres en attente.</summary>
        public long TotalXp => _ledger.TotalXp;

        /// <summary>Dernier total d'expérience confirmé par le serveur.</summary>
        public long ConfirmedXp => _ledger.ServerXp;

        /// <summary>Armes débloquées par le niveau, dans l'ordre de <see cref="WeaponId"/> puis de déblocage.</summary>
        public IReadOnlyList<WeaponId> UnlockedWeapons => _unlocked;

        /// <summary>Dernière récompense rendue par le serveur.</summary>
        public EncounterReward? LastReward { get; private set; }

        /// <summary>Dernière erreur rendue par le backend, <see cref="BackendErrorCode.None"/> s'il n'y en a pas eu.</summary>
        public BackendErrorCode LastBackendError { get; private set; }

        partial void InitProgression()
        {
            _ledger = new ProgressionLedger(_config.Progression, _config.Weapons, _options.TotalXp);
            _announcedLevel = _ledger.Level;
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (weapon.UnlockLevel <= _ledger.Level)
                {
                    _unlocked.Add(weapon.Id);
                }
            }
        }

        /// <summary>Points marqués dans une rencontre créditée : expérience prédite, à réconcilier plus tard.</summary>
        private long PredictXp(int points)
        {
            long predicted = _ledger.AddPredicted(points);
            SyncLevel();
            return predicted;
        }

        /// <summary>Réponse du serveur à un résumé : sa récompense remplace la prédiction, un refus la
        /// retire, avec les points de série que cette rencontre avait comptés comme enregistrés.</summary>
        private void ApplyReward(in BackendResult<EncounterReward> result, in EncounterStake stake)
        {
            long predictedXp = stake.PredictedXp;
            if (result.IsSuccess)
            {
                EncounterReward reward = result.Value!;
                LastReward = reward;
                _ledger.Confirm(predictedXp, reward);
                Emit(new GameEvent(GameEventKind.RewardReceived, _step, amount: reward.Points, detail: reward.Level, flag: true));
            }
            else
            {
                LastBackendError = result.Error;
                _ledger.Reject(predictedXp);
                _player.Streak.Unrecord(stake.Streak, stake.Points);
                if (stake.Streak != _player.Streak.Generation)
                {
                    LastStreakRecordedScore = _player.Streak.LastEndedRecordedScore;
                }
                Emit(new GameEvent(GameEventKind.RewardReceived, _step, detail: (int)result.Error));
            }

            SyncLevel();
        }

        /// <summary>Annonce les niveaux gagnés et débloque leurs armes. Un niveau corrigé à la baisse
        /// par le serveur n'est pas annoncé, et une arme déjà débloquée le reste.</summary>
        private void SyncLevel()
        {
            int level = _ledger.Level;
            if (level <= _announcedLevel)
            {
                _announcedLevel = level;
                return;
            }

            while (_announcedLevel < level)
            {
                _announcedLevel++;
                Emit(new GameEvent(GameEventKind.LevelUp, _step, amount: _announcedLevel));
            }

            OnLevelGained(level);
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (weapon.UnlockLevel <= level && !_unlocked.Contains(weapon.Id))
                {
                    _unlocked.Add(weapon.Id);
                    Emit(new GameEvent(GameEventKind.WeaponUnlocked, _step, weapon: weapon.Id));
                }
            }
        }

        partial void OnLevelGained(int level);
    }
}
