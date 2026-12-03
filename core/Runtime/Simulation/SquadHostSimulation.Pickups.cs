using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;

namespace Game.Core.Simulation
{
    /// <content>
    /// Objets du groupe en escouade (section 2, annexe A, « Objets ») : l'hôte pose ceux de la composition
    /// et propose trousses et caisses de munitions par <c>PlacementReport.pickups</c>, en <c>ENCOUNTER</c>
    /// seulement, avec les règles du solo (<see cref="PickupDirector"/>, <see cref="PickupPlacement"/>) restreintes
    /// à ce que le serveur admet (<c>server/internal/squad/placement.go</c>) :
    /// <list type="bullet">
    /// <item>objet de la composition (<c>WaveState.pickups</c> sans position) : posé autour du premier siège connecté
    /// et en vie (l'hôte d'abord), une seule fois par groupe, sous son identifiant ;</item>
    /// <item>trousse : un siège connecté et en vie dont la vie connue est sous <c>medkit.health_below</c>, moins de
    /// <c>medkit.max_active</c> trousses connues, et <c>medkit.min_interval_s</c> plus
    /// <see cref="PickupLatencyMarginSeconds"/> depuis la dernière proposée ; posée autour de ce siège ;</item>
    /// <item>caisse de munitions : un siège connecté et en vie dont la réserve connue de l'arme en main est sous
    /// <c>ammo_crate.reserve_fraction_below</c>, moins de <c>ammo_crate.max_active</c> caisses connues.</item>
    /// </list>
    /// Un objet proposé compte comme présent jusqu'à ce qu'un <c>WaveState</c> le contienne, puis tant que le
    /// serveur le garde ; s'il n'apparaît jamais, il cesse de compter après <c>despawn_s</c> plus la marge.
    /// Un hôte qui découvre le match en <c>ENCOUNTER</c> (migration) attend un intervalle entier avant sa première
    /// trousse : il ne sait pas quand l'ancien hôte a proposé la dernière. Identifiants proposés : au-dessus de tous
    /// ceux connus du groupe.
    /// </content>
    public sealed partial class SquadHostSimulation
    {
        private readonly List<PickupData> _activePickups = new List<PickupData>();
        private readonly List<PickupData> _proposed = new List<PickupData>();
        private readonly List<double> _proposedAges = new List<double>();
        private readonly List<uint> _placedPickups = new List<uint>();
        private readonly List<PickupData> _reportPickups = new List<PickupData>();
        private readonly List<Vector3> _pickupScratch = new List<Vector3>();
        private readonly double[] _pickupRetry = new double[Enum.GetValues(typeof(PickupType)).Length];
        private double _sinceMedkit = double.PositiveInfinity;
        private double _latencyMargin = 1.0;
        private uint _nextPickupId = 1;

        /// <summary>
        /// Marge, en secondes, ajoutée à l'intervalle entre deux trousses : le serveur mesure cet intervalle à la
        /// réception, et un rapport peut arriver plus vite que le précédent. Borne technique, pas un réglage de jeu.
        /// </summary>
        public double PickupLatencyMarginSeconds
        {
            get => _latencyMargin;
            set => _latencyMargin = value >= 0.0 && value < float.MaxValue
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value), "La marge doit être positive ou nulle et finie.");
        }

        /// <summary>Objets du groupe que l'hôte tient pour présents : ceux du dernier <c>WaveState</c>, moins ceux
        /// ramassés depuis, plus ceux proposés pas encore confirmés.</summary>
        public IReadOnlyList<PickupData> ActivePickups => _activePickups;

        /// <summary>Objet ramassé d'après le serveur (<c>PickupGranted</c>) : il ne compte plus.</summary>
        public void ApplyPickupGranted(PickupGrantedMessage granted)
        {
            _ = granted ?? throw new ArgumentNullException(nameof(granted));
            Remove(_activePickups, granted.PickupId);
            int at = Remove(_proposed, granted.PickupId);
            if (at >= 0)
            {
                _proposedAges.RemoveAt(at);
            }
        }

        private void ApplyPickups(WaveStateMessage wave, bool first, bool newWave)
        {
            if (newWave)
            {
                _placedPickups.Clear();
                _proposed.Clear();
                _proposedAges.Clear();
                _nextPickupId = 1;
            }

            if (first && wave.Phase == MatchPhase.Encounter)
            {
                _sinceMedkit = 0.0;
            }

            _activePickups.Clear();
            for (int n = 0; n < wave.Pickups.Count; n++)
            {
                PickupData pickup = wave.Pickups[n];
                _activePickups.Add(pickup);
                _nextPickupId = Math.Max(_nextPickupId, pickup.PickupId + 1);
                int at = Remove(_proposed, pickup.PickupId);
                if (at >= 0)
                {
                    _proposedAges.RemoveAt(at);
                }
            }

            _activePickups.AddRange(_proposed);
        }

        private void StepPickups(WaveStateMessage wave, float dt)
        {
            _sinceMedkit += dt;
            for (int n = 0; n < _pickupRetry.Length; n++)
            {
                _pickupRetry[n] -= dt;
            }

            for (int n = _proposed.Count - 1; n >= 0; n--)
            {
                _proposedAges[n] += dt;
                if (_proposedAges[n] >= _config.Pickups.DespawnSeconds + _latencyMargin)
                {
                    Remove(_activePickups, _proposed[n].PickupId);
                    _proposed.RemoveAt(n);
                    _proposedAges.RemoveAt(n);
                }
            }

            if (wave.Phase != MatchPhase.Encounter)
            {
                return;
            }

            _reportPickups.Clear();
            int alive = FirstSeatInNeed(null);
            for (int n = 0; n < _activePickups.Count && alive >= 0; n++)
            {
                PickupData pickup = _activePickups[n];
                if (pickup.Position == Vector3.Zero && !_placedPickups.Contains(pickup.PickupId)
                    && TryPlacePickup(pickup.PickupId, pickup.Type, pickup.Weapon, alive))
                {
                    _placedPickups.Add(pickup.PickupId);
                }
            }

            PickupsConfig pickups = _config.Pickups;
            int hurt = FirstSeatInNeed(PickupType.Medkit);
            if (hurt >= 0 && CountPickups(PickupType.Medkit) < pickups.MedkitMaxActive
                && _sinceMedkit + TimeEpsilon >= pickups.MedkitMinIntervalSeconds + _latencyMargin
                && Propose(PickupType.Medkit, hurt))
            {
                _sinceMedkit = 0.0;
            }

            int low = FirstSeatInNeed(PickupType.AmmoCrate);
            if (low >= 0 && CountPickups(PickupType.AmmoCrate) < pickups.AmmoCrateMaxActive)
            {
                Propose(PickupType.AmmoCrate, low);
            }

            if (_reportPickups.Count > 0)
            {
                Placement ??= new PlacementReportMessage();
                Placement.Pickups = _reportPickups.ToArray();
            }
        }

        /// <summary>Premier siège connecté et en vie (ordre de <see cref="SetSeats"/>) qui a besoin de cet objet,
        /// n'importe lequel pour <c>null</c> ; −1 sinon.</summary>
        private int FirstSeatInNeed(PickupType? type)
        {
            for (int n = 0; n < _seats.Count; n++)
            {
                SquadSeatState seat = _seats[n];
                bool need = type == PickupType.Medkit ? seat.Health < _config.Pickups.MedkitHealthBelow
                    : type != PickupType.AmmoCrate || seat.AmmoReserveFraction < _config.Pickups.AmmoCrateReserveFractionBelow;
                if (seat.Connected && seat.Status == PlayerStatus.Alive && !string.IsNullOrEmpty(seat.UserId) && need)
                {
                    return n;
                }
            }

            return -1;
        }

        private int CountPickups(PickupType type)
        {
            int count = 0;
            for (int n = 0; n < _activePickups.Count; n++)
            {
                count += _activePickups[n].Type == type ? 1 : 0;
            }

            return count;
        }

        private bool Propose(PickupType type, int seat)
        {
            if (!TryPlacePickup(_nextPickupId, type, default, seat))
            {
                return false;
            }

            PickupData proposed = _reportPickups[_reportPickups.Count - 1];
            _nextPickupId++;
            _proposed.Add(proposed);
            _proposedAges.Add(0.0);
            _activePickups.Add(proposed);
            return true;
        }

        private bool TryPlacePickup(uint id, PickupType type, WeaponId weapon, int seat)
        {
            if (_pickupRetry[(int)type] > TimeEpsilon)
            {
                return false;
            }

            if (!PickupPlacement.TryFindPoint(_config.Pickups, _seats[seat].CameraPosition, _geometry, _random, _pickupScratch, out Vector3 point))
            {
                _pickupRetry[(int)type] = _config.Pickups.PlacementRetrySeconds;
                return false;
            }

            _reportPickups.Add(new PickupData { PickupId = id, Type = type, Position = point, Weapon = weapon });
            return true;
        }

        private static int Remove(List<PickupData> pickups, uint id)
        {
            for (int n = 0; n < pickups.Count; n++)
            {
                if (pickups[n].PickupId == id)
                {
                    pickups.RemoveAt(n);
                    return n;
                }
            }

            return -1;
        }
    }
}
