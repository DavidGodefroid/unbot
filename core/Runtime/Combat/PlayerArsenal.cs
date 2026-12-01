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
        private readonly double[] _cooldown;
        private readonly bool[] _unlocked;
        private readonly bool[] _loaned;
        private int _equipped = -1;
        private float _reloadRemaining;
        private float _switchRemaining;
        private int _burstShots;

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
            _cooldown = new double[count];
            _unlocked = new bool[count];
            _loaned = new bool[count];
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

        /// <summary>Grossissement courant : celui de l'arme équipée si le zoom est actif, 1 sinon.</summary>
        public float ZoomFactor => IsZoomed ? EquippedConfig.ZoomFactor : 1f;

        /// <summary>Réglages d'armes dont cet arsenal est issu.</summary>
        public WeaponsConfig Weapons => _weapons;

        /// <summary>Arme équipée à sec : chargeur et réserve vides.</summary>
        public bool IsDry => _magazine[_equipped] == 0 && !HasReserve(_equipped);

        /// <summary>
        /// Dispersion du prochain tir de l'arme équipée, en degrés (écart maximal à l'axe de visée) :
        /// la valeur de zoom si le zoom est actif, sinon la base plus l'ajout par balle de la rafale
        /// en cours, plafonnée. Une rafale est une suite de tirs partis chacun dès que la cadence le
        /// permettait ; elle cesse, et la dispersion revient à la base, au premier pas où l'arme
        /// pouvait tirer et ne l'a pas fait (détente relâchée), ou dès un rechargement ou un
        /// changement d'arme. Relâcher moins longtemps que l'intervalle entre deux tirs ne suffit
        /// donc pas à resserrer le tir.
        /// </summary>
        public float SpreadDegrees
        {
            get
            {
                WeaponConfig weapon = EquippedConfig;
                if (IsZoomed && weapon.SpreadZoomedDegrees is float zoomed)
                {
                    return zoomed;
                }

                float spread = weapon.SpreadBaseDegrees + (weapon.SpreadPerShotDegrees * _burstShots);
                return MathF.Min(spread, weapon.SpreadMaxDegrees);
            }
        }

        /// <summary>Dispersion appliquée à la dernière balle partie : celle à passer à <see cref="SpreadCone"/>.</summary>
        public float LastShotSpreadDegrees { get; private set; }

        /// <summary>Débloquée par le niveau ou prêtée par une caisse d'arme.</summary>
        public bool IsAvailable(WeaponId id) => Available(Slot(id));

        public bool IsLoaned(WeaponId id) => _loaned[Slot(id)];

        /// <summary>Part de la réserve maximale restante, de 0 à 1 ; 1 si la réserve est illimitée.</summary>
        public float ReserveFraction(WeaponId id)
        {
            int slot = Slot(id);
            return _weapons.All[slot].ReserveMax is int max ? (float)_reserve[slot] / max : 1f;
        }

        public int Magazine(WeaponId id) => _magazine[Slot(id)];

        /// <summary>Munitions en réserve, <c>null</c> si la réserve est illimitée.</summary>
        public int? Reserve(WeaponId id)
        {
            int slot = Slot(id);
            return _weapons.All[slot].ReserveMax == null ? (int?)null : _reserve[slot];
        }

        /// <summary>
        /// Avance d'un pas. Ordre : minuteries, changement d'arme, rechargement manuel, tir,
        /// rechargement automatique. Rend vrai si une balle est partie pendant ce pas : une au plus,
        /// même si <paramref name="dt"/> dépasse l'intervalle entre deux tirs (la cadence est alors
        /// plafonnée à une balle par pas). Un pas de durée nulle n'a aucun effet et ignore ses entrées.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="dt"/> négatif, infini ou NaN.</exception>
        public bool Tick(float dt, in WeaponInput input)
        {
            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(dt), dt, "Le pas doit être fini et positif ou nul.");
            }

            if (dt == 0f)
            {
                return false;
            }

            // Une arme prête garde au plus un pas d'avance : la phase de la cadence est conservée
            // d'un tir au suivant (pas de dérive), sans accumuler de crédit quand on ne tire pas.
            // En double : l'erreur d'arrondi cumulée sur des milliers de tirs reste négligeable.
            for (int i = 0; i < _cooldown.Length; i++)
            {
                _cooldown[i] = Math.Max(_cooldown[i] - dt, -dt);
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
                LastShotSpreadDegrees = SpreadDegrees;
                _burstShots++;
                _magazine[_equipped]--;
                double carried = _cooldown[_equipped] > -dt ? _cooldown[_equipped] : 0d;
                _cooldown[_equipped] = carried + (1d / weapon.FireRatePerSecond);
                fired = true;
            }
            else if (!idle || _cooldown[_equipped] <= TimeEpsilon)
            {
                _burstShots = 0;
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
                if (Available(i) && weapon.ReserveMax is int max)
                {
                    int before = _reserve[i];
                    _reserve[i] = Math.Min(before + weapon.AmmoCrateRefill, max);
                    added |= _reserve[i] > before;
                }
            }

            return added;
        }

        /// <summary>
        /// Nouveau niveau du joueur : débloque les armes atteintes, chargeur plein. Une arme prêtée
        /// qui se débloque est gardée telle quelle et n'est plus retirée à la mort.
        /// </summary>
        public void SetPlayerLevel(int playerLevel)
        {
            for (int i = 0; i < _unlocked.Length; i++)
            {
                WeaponConfig weapon = _weapons.All[i];
                if (!_unlocked[i] && weapon.UnlockLevel <= playerLevel)
                {
                    _unlocked[i] = true;
                    _magazine[i] = _loaned[i] ? _magazine[i] : weapon.Magazine;
                    _loaned[i] = false;
                }
            }
        }

        /// <summary>
        /// Caisse d'arme : prête une arme non débloquée avec <paramref name="ammo"/> munitions, le
        /// chargeur d'abord, le reste en réserve (plafonnée). Une arme déjà prêtée reçoit les
        /// munitions en réserve. Rend faux, sans effet, si l'arme est déjà débloquée.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="ammo"/> nul ou négatif.</exception>
        public bool LoanWeapon(WeaponId id, int ammo)
        {
            if (ammo <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ammo), ammo, "Un prêt apporte au moins une munition.");
            }

            int slot = Slot(id);
            if (_unlocked[slot])
            {
                return false;
            }

            WeaponConfig weapon = _weapons.All[slot];
            int loaded = _loaned[slot] ? 0 : Math.Min(ammo, weapon.Magazine);
            _magazine[slot] += loaded;
            _reserve[slot] = Math.Min(_reserve[slot] + ammo - loaded, weapon.ReserveMax ?? 0);
            _loaned[slot] = true;
            return true;
        }

        /// <summary>
        /// Mort du joueur : les armes prêtées sont retirées avec leurs munitions, et le rechargement,
        /// le changement d'arme et le zoom en cours sont annulés. Si l'arme équipée était prêtée, la
        /// première arme débloquée est équipée, sans délai. Un chargeur resté vide se recharge de
        /// lui-même au pas suivant.
        /// </summary>
        public void OnPlayerDeath()
        {
            for (int i = 0; i < _loaned.Length; i++)
            {
                if (_loaned[i])
                {
                    _loaned[i] = false;
                    _magazine[i] = 0;
                    _reserve[i] = 0;
                }
            }

            if (!_unlocked[_equipped])
            {
                _equipped = Array.IndexOf(_unlocked, true);
            }

            IsSwitching = false;
            IsReloading = false;
            IsZoomed = false;
            _burstShots = 0;
        }

        private bool Available(int slot) => _unlocked[slot] || _loaned[slot];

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
            if (slot == _equipped || !Available(slot))
            {
                return;
            }

            // Le rechargement en cours est perdu : il faudra le reprendre en revenant sur l'arme.
            _equipped = slot;
            IsSwitching = true;
            _switchRemaining = _weapons.SwitchTimeSeconds;
            IsReloading = false;
            _burstShots = 0;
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
