using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Combat
{
    /// <summary>Entrées d'armes du joueur pour un pas de simulation.</summary>
    public readonly struct WeaponInput
    {
        public WeaponInput(
            bool triggerHeld = false,
            bool triggerPressed = false,
            bool reload = false,
            WeaponId? switchTo = null,
            bool zoom = false)
        {
            TriggerHeld = triggerHeld;
            TriggerPressed = triggerPressed;
            Reload = reload;
            SwitchTo = switchTo;
            Zoom = zoom;
        }

        /// <summary>Le bouton de tir est enfoncé pendant ce pas.</summary>
        public bool TriggerHeld { get; }

        /// <summary>Le bouton de tir vient d'être enfoncé (front montant depuis le pas précédent).</summary>
        public bool TriggerPressed { get; }

        public bool Reload { get; }

        /// <summary>Arme demandée, ou <c>null</c> pour garder l'arme équipée.</summary>
        public WeaponId? SwitchTo { get; }

        public bool Zoom { get; }
    }

    /// <summary>
    /// Armes du joueur : arme équipée, chargeurs, réserves, cadence, rechargement et changement
    /// d'arme (docs/spec.md, section 2 et annexe A). Avance par <see cref="Tick"/> à pas fixe.
    /// </summary>
    public sealed class PlayerArsenal
    {
        // Tolérance sur les minuteries : n pas de 1/30 s ne somment pas exactement à n/30 en flottant.
        private const float TimeEpsilon = 1e-4f;

        private readonly WeaponsConfig _weapons;
        private readonly int[] _magazine;
        private readonly int[] _reserve;
        private readonly float[] _cooldown;
        private readonly bool[] _unlocked;
        private int _equipped = -1;
        private float _reloadRemaining;
        private float _switchRemaining;

        /// <summary>
        /// Arsenal d'un joueur de niveau <paramref name="playerLevel"/> : les armes débloquées
        /// commencent chargeur plein et réserve vide, la première débloquée est équipée.
        /// </summary>
        public PlayerArsenal(WeaponsConfig weapons, int playerLevel)
        {
            _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
            int count = weapons.All.Count;
            _magazine = new int[count];
            _reserve = new int[count];
            _cooldown = new float[count];
            _unlocked = new bool[count];
            for (int i = 0; i < count; i++)
            {
                WeaponConfig weapon = weapons.All[i];
                if (weapon.UnlockLevel <= playerLevel)
                {
                    _unlocked[i] = true;
                    _magazine[i] = weapon.Magazine;
                    _equipped = _equipped < 0 ? i : _equipped;
                }
            }

            if (_equipped < 0)
            {
                throw new ArgumentException("Aucune arme débloquée à ce niveau.", nameof(playerLevel));
            }
        }

        public WeaponId Equipped => EquippedConfig.Id;

        public WeaponConfig EquippedConfig => _weapons.All[_equipped];

        public bool IsReloading { get; private set; }

        /// <summary>Changement d'arme en cours : l'arme équipée ne peut pas encore tirer.</summary>
        public bool IsSwitching { get; private set; }

        /// <summary>Zoom actif : demandé, sur une arme qui en a un, hors changement d'arme.</summary>
        public bool IsZoomed { get; private set; }

        /// <summary>Arme équipée à sec : chargeur et réserve vides.</summary>
        public bool IsDry => _magazine[_equipped] == 0 && !HasReserve(_equipped);

        public bool IsAvailable(WeaponId id) => _unlocked[Slot(id)];

        public int Magazine(WeaponId id) => _magazine[Slot(id)];

        /// <summary>Munitions en réserve, <c>null</c> si la réserve est illimitée.</summary>
        public int? Reserve(WeaponId id)
        {
            int slot = Slot(id);
            return _weapons.All[slot].ReserveMax == null ? (int?)null : _reserve[slot];
        }

        /// <summary>
        /// Avance d'un pas. Ordre : minuteries, changement d'arme, rechargement manuel, tir,
        /// rechargement automatique. Rend vrai si une balle est partie pendant ce pas (une au plus).
        /// </summary>
        public bool Tick(float dt, in WeaponInput input)
        {
            // Une arme prête garde au plus un pas d'avance : la phase de la cadence est conservée
            // d'un tir au suivant (pas de dérive), sans accumuler de crédit quand on ne tire pas.
            for (int i = 0; i < _cooldown.Length; i++)
            {
                _cooldown[i] = MathF.Max(_cooldown[i] - dt, -dt);
            }

            if (IsSwitching)
            {
                _switchRemaining -= dt;
                IsSwitching = _switchRemaining > TimeEpsilon;
            }
            else if (IsReloading)
            {
                _reloadRemaining -= dt;
                if (_reloadRemaining <= TimeEpsilon)
                {
                    CompleteReload();
                }
            }

            if (input.SwitchTo is WeaponId requested)
            {
                TrySwitch(requested);
            }

            WeaponConfig weapon = EquippedConfig;
            IsZoomed = input.Zoom && weapon.ZoomFactor > 1f && !IsSwitching;
            bool idle = !IsSwitching && !IsReloading;
            if (idle && input.Reload && _magazine[_equipped] < weapon.Magazine && HasReserve(_equipped))
            {
                StartReload();
                idle = false;
            }

            bool wantsFire = input.TriggerPressed || (weapon.FireMode == FireMode.Auto && input.TriggerHeld);
            bool fired = false;
            if (idle && wantsFire && _cooldown[_equipped] <= TimeEpsilon && _magazine[_equipped] > 0)
            {
                _magazine[_equipped]--;
                float carried = _cooldown[_equipped] > -dt ? _cooldown[_equipped] : 0f;
                _cooldown[_equipped] = carried + (1f / weapon.FireRatePerSecond);
                fired = true;
            }

            if (idle && _magazine[_equipped] == 0 && HasReserve(_equipped))
            {
                StartReload();
            }

            return fired;
        }

        /// <summary>
        /// Caisse de munitions : ajoute l'apport de chaque arme disponible à sa réserve, plafonnée à
        /// la réserve maximale. Rend faux si rien n'a été ajouté.
        /// </summary>
        public bool AddAmmoCrate()
        {
            bool added = false;
            for (int i = 0; i < _reserve.Length; i++)
            {
                WeaponConfig weapon = _weapons.All[i];
                if (_unlocked[i] && weapon.ReserveMax is int max)
                {
                    int before = _reserve[i];
                    _reserve[i] = Math.Min(before + weapon.AmmoCrateRefill, max);
                    added |= _reserve[i] > before;
                }
            }

            return added;
        }

        private bool HasReserve(int slot) => _weapons.All[slot].ReserveMax == null || _reserve[slot] > 0;

        private int Slot(WeaponId id)
        {
            for (int i = 0; i < _weapons.All.Count; i++)
            {
                if (_weapons.All[i].Id == id)
                {
                    return i;
                }
            }

            throw new ArgumentOutOfRangeException(nameof(id), id, "Arme inconnue.");
        }

        private void TrySwitch(WeaponId id)
        {
            int slot = Slot(id);
            if (slot == _equipped || !_unlocked[slot])
            {
                return;
            }

            // Le rechargement en cours est perdu : il faudra le reprendre en revenant sur l'arme.
            _equipped = slot;
            IsSwitching = true;
            _switchRemaining = _weapons.SwitchTimeSeconds;
            IsReloading = false;
        }

        private void StartReload()
        {
            IsReloading = true;
            _reloadRemaining = EquippedConfig.ReloadSeconds;
        }

        private void CompleteReload()
        {
            IsReloading = false;
            WeaponConfig weapon = EquippedConfig;
            int needed = weapon.Magazine - _magazine[_equipped];
            if (weapon.ReserveMax != null)
            {
                needed = Math.Min(needed, _reserve[_equipped]);
                _reserve[_equipped] -= needed;
            }

            _magazine[_equipped] += needed;
        }
    }
}
