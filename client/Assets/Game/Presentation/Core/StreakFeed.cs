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
    /// Record : celui que juge le cœur (<c>GameSimulation.LastStreakRecord</c>, issue #328), relu à
    /// chaque image. <see cref="StreakRecord.Confirmed"/> : la part de la série acceptée par le serveur
    /// bat le meilleur score confirmé d'avant elle ; <see cref="StreakRecord.Pending"/> : seule sa
    /// prédiction le bat, et une réponse du serveur est encore attendue ou perdue ; sinon
    /// <see cref="StreakRecord.None"/>. Une réponse arrivée après la mort peut le faire changer.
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

        public StreakFeed(PresentationSettings settings, GameSimulation simulation)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _sim = simulation ?? throw new ArgumentNullException(nameof(simulation));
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

            StreakRecord record = RecordOf(_sim.LastStreakRecord);
            if (record != LastStreakRecord)
            {
                LastStreakRecord = record;
                LastStreakVersion++;
            }
        }

        private static StreakRecord RecordOf(StreakRecordState state)
        {
            return state == StreakRecordState.Confirmed ? StreakRecord.Confirmed
                : state == StreakRecordState.Pending ? StreakRecord.Pending
                : StreakRecord.None;
        }

        private void OnEvent(in GameEvent e)
        {
            switch (e.Kind)
            {
                case GameEventKind.RobotDestroyed:
                    Rank(new KillEntry((RobotType)e.Detail, e.Amount, e.Flag));
                    break;
                case GameEventKind.PlayerDied:
                    Array.Copy(_kills, _lastKills, TopKills);
                    Array.Clear(_kills, 0, TopKills);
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
