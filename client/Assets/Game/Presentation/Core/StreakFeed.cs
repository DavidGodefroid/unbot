using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Core.Simulation;

namespace Game.Presentation
{
    /// <summary>Un robot détruit pendant la série (écran de récupération : meilleurs kills).</summary>
    public readonly struct KillEntry
    {
        public KillEntry(RobotType type, int points, bool weakPoint)
        {
            (Type, Points, WeakPoint) = (type, points, weakPoint);
        }

        public RobotType Type { get; }
        public int Points { get; }
        public bool WeakPoint { get; }
    }

    /// <summary>Record de la dernière série, tel que le serveur l'a jugé.</summary>
    public enum StreakRecord
    {
        /// <summary>Pas de record, ou record refusé par le serveur.</summary>
        None = 0,

        /// <summary>Record prédit par le client, pas encore validé : « à confirmer ».</summary>
        Pending = 1,

        /// <summary>Le serveur a accepté toutes les réponses attendues à la mort, celle au résumé qui la porte comprise.</summary>
        Confirmed = 2,
    }

    /// <summary>
    /// Messages brefs du combat (niveau atteint, arme débloquée, objet ramassé), montrés l'un après
    /// l'autre, et suivi de la série pour l'écran de fin de série (annexe C, « À terre, Récupération » :
    /// score de la série, meilleurs kills, record). Tableaux alloués une fois : une image n'alloue rien.
    /// <para>
    /// Record : la prédiction du client ne suffit pas. À la mort, un record prédit est
    /// <see cref="StreakRecord.Pending"/> ; il devient <see cref="StreakRecord.Confirmed"/> quand
    /// toutes les réponses attendues à la mort, dont celle au résumé qui la porte, sont des
    /// acceptations et que la part enregistrée de la série bat toujours l'ancien record ; un refus le
    /// retire, une réponse absente (hors ligne) le laisse « à confirmer ». <c>RewardReceived</c> ne dit
    /// pas à quel résumé il répond (issue #328) : chaque groupe crédité terminé envoie un résumé qui
    /// reçoit exactement une réponse, d'où le compte des réponses attendues.
    /// </para>
    /// </summary>
    public sealed class StreakFeed
    {
        /// <summary>Nombre de meilleurs kills gardés pour l'écran de fin de série.</summary>
        public const int TopKills = 3;

        /// <summary>Messages en attente au plus ; au-delà, le plus ancien en attente est oublié.</summary>
        public const int QueuedToasts = 4;

        private readonly PresentationSettings _settings;
        private readonly GameSimulation _sim;
        private readonly KillEntry[] _kills = new KillEntry[TopKills];
        private readonly KillEntry[] _lastKills = new KillEntry[TopKills];
        private readonly string[] _queuedKeys = new string[QueuedToasts];
        private readonly int[] _queuedNumbers = new int[QueuedToasts];
        private readonly string[] _queuedWeapons = new string[QueuedToasts];
        private int _queueHead, _queueCount;
        private float _toastLeft;
        private long _bestBeforeStreak, _recordToBeat;
        private bool _groupCredited, _deathSummarySent, _recordUnanswered;
        private int _summariesInFlight, _answersAwaited;

        public StreakFeed(PresentationSettings settings, GameSimulation simulation)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _sim = simulation ?? throw new ArgumentNullException(nameof(simulation));
            _bestBeforeStreak = simulation.BestStreakScore;
        }

        /// <summary>Message bref : clé, avec un nombre (niveau, munitions) et une clé d'arme en
        /// arguments ; <c>null</c> sans message.</summary>
        public string ToastKey { get; private set; }

        public int ToastNumber { get; private set; }

        public string ToastWeaponKey { get; private set; }

        /// <summary>Change à chaque message montré ou retiré : deux messages identiques de suite se voient.</summary>
        public int ToastVersion { get; private set; }

        /// <summary>Change quand l'écran de fin de série change (mort, record révisé).</summary>
        public int LastStreakVersion { get; private set; }

        public int StreakKills => _sim.StreakKills;

        /// <summary>Meilleurs kills de la série en cours, du plus gros au plus petit ; cases vides à 0 point.</summary>
        public IReadOnlyList<KillEntry> Kills => _kills;

        /// <summary>Meilleurs kills de la dernière série terminée par une mort.</summary>
        public IReadOnlyList<KillEntry> LastStreakKills => _lastKills;

        /// <summary>Record de la dernière série : « Nouveau record ! » seulement s'il est confirmé.</summary>
        public StreakRecord LastStreakRecord { get; private set; }

        public static string RobotKeyOf(RobotType type)
        {
            return type == RobotType.Scout ? TextKey.RobotScout
                : type == RobotType.Brute ? TextKey.RobotBrute
                : type == RobotType.Marksman ? TextKey.RobotMarksman
                : TextKey.RobotSoldier;
        }

        /// <summary>Clé de la ligne de record de l'écran de fin de série, <c>null</c> sans record.</summary>
        public static string RecordKeyOf(StreakRecord record)
        {
            return record == StreakRecord.Confirmed ? TextKey.RecoveryRecord
                : record == StreakRecord.Pending ? TextKey.RecoveryRecordPending
                : null;
        }

        public void Update(IReadOnlyList<GameEvent> events, float deltaSeconds)
        {
            _toastLeft = MathF.Max(0f, _toastLeft - MathF.Max(0f, deltaSeconds));
            if (_toastLeft <= 0f)
            {
                ShowNextToast();
            }

            for (int i = 0; events != null && i < events.Count; i++)
            {
                OnEvent(events[i]);
            }
        }

        private void OnEvent(in GameEvent e)
        {
            switch (e.Kind)
            {
                case GameEventKind.RobotDestroyed:
                    Rank(new KillEntry((RobotType)e.Detail, e.Amount, e.Flag));
                    break;
                case GameEventKind.GroupStarted:
                    _groupCredited = e.Flag;
                    break;
                case GameEventKind.GroupEnded:
                    // Groupe crédité terminé : un résumé envoyé, donc une réponse à venir.
                    _summariesInFlight += _groupCredited ? 1 : 0;
                    _deathSummarySent |= _groupCredited && !e.Flag;
                    _groupCredited = false;
                    break;
                case GameEventKind.RewardReceived:
                    OnReward(e.Flag, (BackendErrorCode)e.Detail);
                    break;
                case GameEventKind.PlayerDied:
                    Array.Copy(_kills, _lastKills, TopKills);
                    Array.Clear(_kills, 0, TopKills);
                    // Record prédit : la part enregistrée de la série dépasse le meilleur score d'avant elle.
                    _recordToBeat = _bestBeforeStreak;
                    LastStreakRecord = _sim.LastStreakRecordedScore > _recordToBeat ? StreakRecord.Pending : StreakRecord.None;
                    // Sans résumé portant la mort (mort entre deux groupes), aucune réponse ne la valide.
                    _answersAwaited = _deathSummarySent ? _summariesInFlight : 0;
                    (_deathSummarySent, _recordUnanswered) = (false, false);
                    _bestBeforeStreak = Math.Max(_bestBeforeStreak, _sim.BestStreakScore);
                    LastStreakVersion++;
                    break;
                case GameEventKind.LevelUp:
                    Toast(TextKey.ToastLevelUp, e.Amount, null);
                    break;
                case GameEventKind.WeaponUnlocked:
                    Toast(TextKey.ToastWeaponUnlocked, 0, HudModel.WeaponKeyOf(e.Weapon));
                    break;
                case GameEventKind.PickupCollected:
                    var type = (PickupType)e.Detail;
                    Toast(type == PickupType.Medkit ? TextKey.ToastMedkit : type == PickupType.AmmoCrate ? TextKey.ToastAmmo : TextKey.ToastWeaponLoaned,
                        e.Amount, type == PickupType.WeaponCrate ? HudModel.WeaponKeyOf(e.Weapon) : null);
                    break;
            }
        }

        private void OnReward(bool accepted, BackendErrorCode error)
        {
            _summariesInFlight = Math.Max(0, _summariesInFlight - 1);
            if (LastStreakRecord != StreakRecord.Pending || _answersAwaited <= 0)
            {
                return;
            }

            if (!accepted && error != BackendErrorCode.Offline)
            {
                // Un résumé refusé, peut-être celui de la mort : le record n'est pas validé.
                (LastStreakRecord, _answersAwaited) = (StreakRecord.None, 0);
                LastStreakVersion++;
                return;
            }

            _recordUnanswered |= !accepted;
            if (--_answersAwaited == 0 && !_recordUnanswered)
            {
                // Toutes les réponses sont des acceptations ; le serveur a pu corriger le score.
                LastStreakRecord = _sim.LastStreakRecordedScore > _recordToBeat ? StreakRecord.Confirmed : StreakRecord.None;
                LastStreakVersion++;
            }
        }

        private void Toast(string key, int number, string weaponKey)
        {
            if (ToastKey == null)
            {
                (ToastKey, ToastNumber, ToastWeaponKey) = (key, number, weaponKey);
                _toastLeft = _settings.ToastSeconds;
                ToastVersion++;
                return;
            }

            if (_queueCount == QueuedToasts)
            {
                (_queueHead, _queueCount) = ((_queueHead + 1) % QueuedToasts, _queueCount - 1);
            }

            int slot = (_queueHead + _queueCount++) % QueuedToasts;
            (_queuedKeys[slot], _queuedNumbers[slot], _queuedWeapons[slot]) = (key, number, weaponKey);
        }

        /// <summary>Le message affiché a fait son temps : le suivant de la file, ou plus rien.</summary>
        private void ShowNextToast()
        {
            if (ToastKey == null)
            {
                return;
            }

            ToastKey = null;
            ToastVersion++;
            if (_queueCount > 0)
            {
                int slot = _queueHead;
                (_queueHead, _queueCount) = ((_queueHead + 1) % QueuedToasts, _queueCount - 1);
                Toast(_queuedKeys[slot], _queuedNumbers[slot], _queuedWeapons[slot]);
            }
        }

        /// <summary>Insertion dans le classement : plus de points d'abord ; à égalité, le premier garde sa place.</summary>
        private void Rank(KillEntry kill)
        {
            for (int i = 0; i < TopKills; i++)
            {
                if (kill.Points > _kills[i].Points)
                {
                    Array.Copy(_kills, i, _kills, i + 1, TopKills - i - 1);
                    _kills[i] = kill;
                    return;
                }
            }
        }
    }
}
