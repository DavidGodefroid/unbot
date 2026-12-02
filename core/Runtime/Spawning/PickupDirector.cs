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
    /// Un objet n'est ramassé que par un joueur debout à qui il sert : une trousse si sa vie est sous
    /// le maximum, une caisse de munitions si une de ses réserves finies n'est pas pleine ; sinon il
    /// reste pour un autre joueur. Si plusieurs joueurs sont à portée au même pas, le premier de la
    /// liste le prend. Un objet apparaît autour du premier joueur debout de la liste qui en a besoin.
    /// Chaque objet reçoit ici un identifiant unique et croissant sur toute la partie, y compris ceux
    /// de la rencontre, dont l'identifiant d'origine est gardé dans <see cref="PickupEvent.EncounterPickupId"/>.
    /// Ordre d'un pas : ramassages, disparitions, objets de la rencontre en attente, trousse, caisse
    /// de munitions. Un pas sans événement n'alloue rien. Les durées (âge d'un objet, délai entre deux
    /// trousses, attente avant une nouvelle recherche) sont cumulées en double précision : à 30 Hz un
    /// objet disparaît exactement 3 600 pas après son apparition, pas à un pas près.
    /// </remarks>
    public sealed class PickupDirector
    {
        private readonly BalanceConfig _config;
        private readonly PickupsConfig _pickups;
        private readonly float _placementRetrySeconds;
        private readonly double[] _retryIn = new double[Enum.GetValues(typeof(PickupType)).Length];
        private readonly List<PickupEvent> _active = new List<PickupEvent>();
        private readonly List<double> _ages = new List<double>();
        private readonly List<EncounterPickup> _pending = new List<EncounterPickup>();
        private readonly List<Vector3> _scratch = new List<Vector3>();
        private double _sinceMedkit = double.PositiveInfinity;
        private uint _nextId = 1;

        /// <param name="config">Réglages.</param>
        /// <param name="placementRetrySeconds">Attente après une recherche de point sans résultat,
        /// comptée par type d'objet ; 0 = nouvelle tentative à chaque pas.</param>
        public PickupDirector(BalanceConfig config, float placementRetrySeconds = 0f)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _pickups = config.Pickups;
            _placementRetrySeconds = placementRetrySeconds;
        }

        /// <summary>Objets présents, sous la forme de leur événement d'apparition.</summary>
        public IReadOnlyList<PickupEvent> Active => _active;

        /// <summary>Début d'un groupe : objets fournis par la rencontre (caisse d'arme), posés au prochain
        /// pas. Ceux du groupe précédent qui n'ont pas trouvé de point sont abandonnés ; ceux déjà posés restent.</summary>
        public void BeginGroup(IReadOnlyList<EncounterPickup> encounterPickups)
        {
            _ = encounterPickups ?? throw new ArgumentNullException(nameof(encounterPickups));
            _pending.Clear();
            for (int i = 0; i < encounterPickups.Count; i++)
            {
                _pending.Add(encounterPickups[i] ?? throw new ArgumentException("Objet de rencontre nul.", nameof(encounterPickups)));
            }
        }

        /// <summary>Avance d'un pas et ajoute les événements à <paramref name="events"/>.</summary>
        public void Tick(float dt, IReadOnlyList<PickupPlayerState> players, IWorldGeometry geometry, IRandom random, IList<PickupEvent> events)
        {
            _ = players ?? throw new ArgumentNullException(nameof(players));
            _ = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _ = random ?? throw new ArgumentNullException(nameof(random));
            _ = events ?? throw new ArgumentNullException(nameof(events));

            _sinceMedkit += dt;
            for (int i = 0; i < _retryIn.Length; i++)
            {
                _retryIn[i] -= dt;
            }

            for (int i = _active.Count - 1; i >= 0; i--)
            {
                _ages[i] += dt;
                PickupEvent pickup = _active[i];
                int taker = FindTaker(pickup, players);
                if (taker < 0 && _ages[i] < _pickups.DespawnSeconds)
                {
                    continue;
                }

                PickupEventKind kind = taker >= 0 ? PickupEventKind.PickedUp : PickupEventKind.Despawned;
                events.Add(new PickupEvent(kind, pickup.PickupId, pickup.Type, pickup.Position, taker, pickup.Weapon, pickup.LoanAmmo, pickup.EncounterPickupId));
                _active.RemoveAt(i);
                _ages.RemoveAt(i);
            }

            int first = FirstPlayer(players, PickupType.WeaponCrate);
            for (int i = 0; i < _pending.Count && first >= 0; i++)
            {
                EncounterPickup pending = _pending[i];
                int ammo = 0;
                if (pending.Weapon.HasValue)
                {
                    _pickups.WeaponCrateLoanAmmo.TryGetValue(pending.Weapon.Value, out ammo);
                }

                if (TrySpawn(pending.Type, pending.Weapon, ammo, pending.PickupId, players[first], geometry, random, events))
                {
                    _pending.RemoveAt(i--);
                }
            }

            int hurt = FirstPlayer(players, PickupType.Medkit);
            if (hurt >= 0
                && Count(PickupType.Medkit) < _pickups.MedkitMaxActive
                && _sinceMedkit >= _pickups.MedkitMinIntervalSeconds
                && TrySpawn(PickupType.Medkit, null, 0, 0, players[hurt], geometry, random, events))
            {
                _sinceMedkit = 0.0;
            }

            int low = FirstPlayer(players, PickupType.AmmoCrate);
            if (low >= 0 && Count(PickupType.AmmoCrate) < _pickups.AmmoCrateMaxActive)
            {
                TrySpawn(PickupType.AmmoCrate, null, 0, 0, players[low], geometry, random, events);
            }
        }

        /// <summary>Premier joueur debout qui déclenche l'apparition de ce type d'objet (tout joueur
        /// debout pour un objet de la rencontre), ou −1.</summary>
        private int FirstPlayer(IReadOnlyList<PickupPlayerState> players, PickupType trigger)
        {
            for (int i = 0; i < players.Count; i++)
            {
                PickupPlayerState player = players[i];
                bool triggers = trigger == PickupType.Medkit ? player.Health < _pickups.MedkitHealthBelow
                    : trigger != PickupType.AmmoCrate || HasReserveBelow(player, _pickups.AmmoCrateReserveFractionBelow);
                if (player.IsAlive && triggers)
                {
                    return i;
                }
            }

            return -1;
        }

        private int FindTaker(in PickupEvent pickup, IReadOnlyList<PickupPlayerState> players)
        {
            float radius = _pickups.PickupRadiusMeters;
            for (int i = 0; i < players.Count; i++)
            {
                PickupPlayerState player = players[i];
                float dx = player.Position.X - pickup.Position.X;
                float dz = player.Position.Z - pickup.Position.Z;
                if (player.IsAlive && (dx * dx) + (dz * dz) <= radius * radius && IsUseful(pickup.Type, player))
                {
                    return i;
                }
            }

            return -1;
        }

        private bool IsUseful(PickupType type, PickupPlayerState player)
        {
            switch (type)
            {
                case PickupType.Medkit:
                    return player.Health < _config.Player.MaxHealth;
                case PickupType.AmmoCrate:
                    return HasReserveBelow(player, 1f);
                default:
                    return true;
            }
        }

        /// <summary>Vrai si une arme équipée à réserve finie a moins que cette part de sa réserve maximale.</summary>
        private bool HasReserveBelow(PickupPlayerState player, float fraction)
        {
            IReadOnlyList<WeaponConfig> weapons = _config.Weapons.All;
            for (int i = 0; i < weapons.Count; i++)
            {
                WeaponConfig weapon = weapons[i];
                if (weapon.ReserveMax.HasValue
                    && player.Carries(weapon.Id)
                    && player.GetReserve(weapon.Id) < fraction * weapon.ReserveMax.Value)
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
            PickupType type, WeaponId? weapon, int loanAmmo, uint encounterPickupId, PickupPlayerState near, IWorldGeometry geometry, IRandom random, IList<PickupEvent> events)
        {
            if (_retryIn[(int)type] > 0f)
            {
                return false;
            }

            if (!PickupPlacement.TryFindPoint(_pickups, near.Position, geometry, random, _scratch, out Vector3 point))
            {
                _retryIn[(int)type] = _placementRetrySeconds;
                return false;
            }

            var spawned = new PickupEvent(PickupEventKind.Spawned, _nextId++, type, point, -1, weapon, loanAmmo, encounterPickupId);
            _active.Add(spawned);
            _ages.Add(0.0);
            events.Add(spawned);
            return true;
        }
    }
}
