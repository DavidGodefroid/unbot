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

    /// <summary>
    /// Messages brefs du combat (niveau atteint, arme débloquée, objet ramassé) et suivi de la série
    /// pour l'écran de fin de série (annexe C, « À terre, Récupération » : score de la série,
    /// meilleurs kills). Tableaux alloués une fois : une image n'alloue rien.
    /// </summary>
    public sealed class StreakFeed
    {
        /// <summary>Nombre de meilleurs kills gardés pour l'écran de fin de série.</summary>
        public const int TopKills = 3;

        private readonly PresentationSettings _settings;
        private readonly GameSimulation _sim;
        private readonly KillEntry[] _kills = new KillEntry[TopKills];
        private readonly KillEntry[] _lastKills = new KillEntry[TopKills];
        private float _toastLeft;
        private long _bestBeforeStreak;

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

        public int StreakKills => _sim.StreakKills;

        /// <summary>Meilleurs kills de la série en cours, du plus gros au plus petit ; cases vides à 0 point.</summary>
        public IReadOnlyList<KillEntry> Kills => _kills;

        /// <summary>Meilleurs kills de la dernière série terminée par une mort.</summary>
        public IReadOnlyList<KillEntry> LastStreakKills => _lastKills;

        /// <summary>La dernière série a battu le record du joueur (sa part enregistrée seulement).</summary>
        public bool LastStreakRecord { get; private set; }

        public static string RobotKeyOf(RobotType type)
        {
            return type == RobotType.Scout ? TextKey.RobotScout
                : type == RobotType.Brute ? TextKey.RobotBrute
                : type == RobotType.Marksman ? TextKey.RobotMarksman
                : TextKey.RobotSoldier;
        }

        public void Update(IReadOnlyList<GameEvent> events, float deltaSeconds)
        {
            _toastLeft = MathF.Max(0f, _toastLeft - MathF.Max(0f, deltaSeconds));
            if (_toastLeft <= 0f)
            {
                ToastKey = null;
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
                case GameEventKind.PlayerDied:
                    Array.Copy(_kills, _lastKills, TopKills);
                    Array.Clear(_kills, 0, TopKills);
                    // Record : la part enregistrée de la série dépasse le meilleur score d'avant elle.
                    LastStreakRecord = _sim.LastStreakRecordedScore > _bestBeforeStreak;
                    _bestBeforeStreak = Math.Max(_bestBeforeStreak, _sim.BestStreakScore);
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
            (ToastKey, ToastNumber, ToastWeaponKey) = (key, number, weaponKey);
            _toastLeft = _settings.ToastSeconds;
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
