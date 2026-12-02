using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Le HUD d'escouade (annexe C) lu sur <see cref="SquadSession"/> : vie, statut et série d'après le
    /// serveur, armes et couverture du joueur, coéquipiers avec leur pseudonyme et leur relève ; pour le
    /// HUD de combat (<see cref="CombatHud"/>) : sélecteur d'armes, groupe, entracte, robots restants.
    /// </summary>
    public sealed class SquadHudSource : ISquadHudSource, ICombatHudSource
    {
        private readonly BalanceConfig _config;
        private readonly SquadSession _session;
        private readonly List<SquadMate> _mates = new List<SquadMate>();

        public SquadHudSource(BalanceConfig config, SquadSession session)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _session = session ?? throw new ArgumentNullException(nameof(session));
        }

        public int Health => _session.Health;

        public int MaxHealth => _config.Player.MaxHealth;

        public bool InCover => _session.InCover;

        public WeaponId Weapon => _session.Arsenal.Equipped;

        public int Magazine => _session.Arsenal.Magazine(Weapon);

        public int? Reserve => _session.Arsenal.Reserve(Weapon);

        public bool IsReloading => _session.Arsenal.IsReloading;

        public float SpreadDegrees => _session.Arsenal.SpreadDegrees;

        public long StreakScore => Score?.StreakScore ?? 0;

        public float Multiplier => Score?.Multiplier ?? 1f;

        public PlayerStatus Status => _session.OwnStatus;

        public float DownedSecondsRemaining => _session.DownedSecondsRemaining;

        public float ReviveProgress => _session.ReviveProgress;

        public WeaponId Equipped => _session.Arsenal.Equipped;

        public bool IsSwitchingWeapon => _session.Arsenal.IsSwitching;

        public float ZoomFactor => _session.Arsenal.ZoomFactor;

        public int Wave => _session.Wave;

        public float NextWaveSeconds => _session.NextWaveSeconds;

        public int RobotsLeft => _session.RobotsLeft;

        public IReadOnlyList<PickupEvent> Pickups => Array.Empty<PickupEvent>();

        public WeaponAccess AccessOf(WeaponId weapon) => _session.Arsenal.IsLoaned(weapon) ? WeaponAccess.Loaned
            : _session.Arsenal.IsAvailable(weapon) ? WeaponAccess.Unlocked : WeaponAccess.Locked;

        public int MagazineOf(WeaponId weapon) => _session.Arsenal.Magazine(weapon);

        public int? ReserveOf(WeaponId weapon) => _session.Arsenal.Reserve(weapon);

        /// <summary>Coéquipiers à marquer après le dernier pas, repère local.</summary>
        public IReadOnlyList<SquadMate> Mates
        {
            get
            {
                _mates.Clear();
                foreach (SquadTeammateView mate in _session.Teammates)
                {
                    float revive = mate.Status == PlayerStatus.Downed && _session.State.Downed.TryGetValue(mate.Seat, out DownedStateMessage downed) ? downed.ReviveProgress : 0f;
                    _mates.Add(new SquadMate(mate.Seat, _session.State.NameOf(mate.Seat), mate.Camera, mate.Status, revive));
                }

                return _mates;
            }
        }

        private ScoreUpdateMessage Score => _session.State.Scores.TryGetValue(_session.LocalSeat, out ScoreUpdateMessage score) ? score : null;
    }
}
