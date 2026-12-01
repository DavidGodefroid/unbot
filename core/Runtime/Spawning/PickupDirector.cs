using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Spawning
{
    /// <summary>
    /// Règles des objets à ramasser (section 2, « Vie, soin, mort », et annexe A, « Objets »).
    /// Une instance par partie, avancée à pas fixe par <see cref="Tick"/>.
    /// </summary>
    /// <remarks>
    /// Interprétations : « passe sous » est un état, pas un front (une trousse disparue sans être
    /// ramassée est remplacée si la vie est toujours sous le seuil) ; les 45 s se comptent entre deux
    /// apparitions de trousse ; « arme équipée » veut dire débloquée ou prêtée, avec une réserve finie ;
    /// la distance de ramassage est horizontale, l'objet étant au sol et le téléphone tenu en main.
    /// Ordre d'un pas : ramassages (joueurs dans l'ordre de la liste), disparitions, objets de la
    /// rencontre en attente, trousse, caisse de munitions. Tant qu'aucun point n'est valide,
    /// l'apparition est retentée après l'intervalle donné au constructeur (par défaut, au pas suivant).
    /// </remarks>
    public sealed class PickupDirector
    {
        private readonly BalanceConfig _config;
        private readonly PickupsConfig _pickups;
        private readonly List<PickupEvent> _active = new List<PickupEvent>();
        private readonly List<float> _ages = new List<float>();
        private readonly List<EncounterPickup> _pending = new List<EncounterPickup>();
        private readonly List<Vector3> _scratch = new List<Vector3>();
        private readonly Func<PickupPlayerState, bool> _isHurt;
        private readonly Func<PickupPlayerState, bool> _isLowOnAmmo;
        private float _sinceMedkit = float.PositiveInfinity;
        private readonly float _placementRetrySeconds;
        private float _retryIn;
        private uint _nextId = 1;

        /// <param name="config">Réglages.</param>
        /// <param name="placementRetrySeconds">Attente après une recherche de point sans résultat,
        /// commune à tous les objets ; 0 = nouvelle tentative à chaque pas.</param>
        public PickupDirector(BalanceConfig config, float placementRetrySeconds = 0f)
        {
            _placementRetrySeconds = placementRetrySeconds;
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _pickups = config.Pickups;

            // Délégués créés une fois : rien n'est alloué à chaque pas.
            _isHurt = player => player.Health < _pickups.MedkitHealthBelow;
            _isLowOnAmmo = IsLowOnAmmo;
        }

        /// <summary>Objets présents, sous la forme de leur événement d'apparition.</summary>
        public IReadOnlyList<PickupEvent> Active => _active;

        /// <summary>Début d'un groupe : objets fournis par la rencontre (caisse d'arme), posés au prochain
        /// pas. Ceux du groupe précédent qui n'ont pas trouvé de point sont abandonnés.</summary>
        public void BeginGroup(IReadOnlyList<EncounterPickup> encounterPickups)
        {
            _ = encounterPickups ?? throw new ArgumentNullException(nameof(encounterPickups));
            _pending.Clear();
            for (int i = 0; i < encounterPickups.Count; i++)
            {
                _pending.Add(encounterPickups[i]);
                _nextId = Math.Max(_nextId, encounterPickups[i].PickupId + 1);
            }
        }

        /// <summary>Avance d'un pas et ajoute les événements à <paramref name="events"/>.</summary>
        public void Tick(float dt, IReadOnlyList<PickupPlayerState> players, IWorldGeometry geometry, IRandom random, IList<PickupEvent> events)
        {
            _ = players ?? throw new ArgumentNullException(nameof(players));
            _ = events ?? throw new ArgumentNullException(nameof(events));

            _sinceMedkit += dt;
            _retryIn -= dt;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                _ages[i] += dt;
                PickupEvent pickup = _active[i];
                int taker = FindTaker(pickup.Position, players);
                if (taker < 0 && _ages[i] < _pickups.DespawnSeconds)
                {
                    continue;
                }

                PickupEventKind kind = taker >= 0 ? PickupEventKind.PickedUp : PickupEventKind.Despawned;
                events.Add(new PickupEvent(kind, pickup.PickupId, pickup.Type, pickup.Position, taker, pickup.Weapon, pickup.LoanAmmo));
                _active.RemoveAt(i);
                _ages.RemoveAt(i);
            }

            int first = FirstPlayer(players, null);
            for (int i = _pending.Count - 1; i >= 0 && first >= 0; i--)
            {
                EncounterPickup pending = _pending[i];
                int ammo = 0;
                if (pending.Weapon.HasValue)
                {
                    _pickups.WeaponCrateLoanAmmo.TryGetValue(pending.Weapon.Value, out ammo);
                }

                if (TrySpawn(pending.PickupId, pending.Type, pending.Weapon, ammo, players[first], geometry, random, events))
                {
                    _pending.RemoveAt(i);
                }
            }

            int hurt = FirstPlayer(players, _isHurt);
            if (hurt >= 0
                && Count(PickupType.Medkit) < _pickups.MedkitMaxActive
                && _sinceMedkit >= _pickups.MedkitMinIntervalSeconds
                && TrySpawn(_nextId, PickupType.Medkit, null, 0, players[hurt], geometry, random, events))
            {
                _nextId++;
                _sinceMedkit = 0f;
            }

            int low = FirstPlayer(players, _isLowOnAmmo);
            if (low >= 0
                && Count(PickupType.AmmoCrate) < _pickups.AmmoCrateMaxActive
                && TrySpawn(_nextId, PickupType.AmmoCrate, null, 0, players[low], geometry, random, events))
            {
                _nextId++;
            }
        }

        private static int FirstPlayer(IReadOnlyList<PickupPlayerState> players, Func<PickupPlayerState, bool>? condition)
        {
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i].IsAlive && (condition == null || condition(players[i])))
                {
                    return i;
                }
            }

            return -1;
        }

        private int FindTaker(Vector3 position, IReadOnlyList<PickupPlayerState> players)
        {
            for (int i = 0; i < players.Count; i++)
            {
                float dx = players[i].Position.X - position.X;
                float dz = players[i].Position.Z - position.Z;
                if (players[i].IsAlive && (dx * dx) + (dz * dz) <= _pickups.PickupRadiusMeters * _pickups.PickupRadiusMeters)
                {
                    return i;
                }
            }

            return -1;
        }

        private bool IsLowOnAmmo(PickupPlayerState player)
        {
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (weapon.ReserveMax.HasValue
                    && player.Carries(weapon.Id)
                    && player.GetReserve(weapon.Id) < _pickups.AmmoCrateReserveFractionBelow * weapon.ReserveMax.Value)
                {
                    return true;
                }
            }

            return false;
        }

        private int Count(PickupType type)
        {
            int count = 0;
            for (int i = 0; i < _active.Count; i++)
            {
                count += _active[i].Type == type ? 1 : 0;
            }

            return count;
        }

        private bool TrySpawn(
            uint id, PickupType type, WeaponId? weapon, int loanAmmo, PickupPlayerState near, IWorldGeometry geometry, IRandom random, IList<PickupEvent> events)
        {
            if (_retryIn > 0f)
            {
                return false;
            }

            if (!PickupPlacement.TryFindPoint(_pickups, near.Position, geometry, random, _scratch, out Vector3 point))
            {
                _retryIn = _placementRetrySeconds;
                return false;
            }

            var spawned = new PickupEvent(PickupEventKind.Spawned, id, type, point, -1, weapon, loanAmmo);
            _active.Add(spawned);
            _ages.Add(0f);
            events.Add(spawned);
            return true;
        }
    }
}
