using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Spawning;

namespace Game.Presentation
{
    /// <summary>Accès d'une arme du sélecteur.</summary>
    public enum WeaponAccess
    {
        /// <summary>Pas encore débloquée : niveau requis affiché.</summary>
        Locked = 0,
        Unlocked = 1,

        /// <summary>Prêtée par une caisse d'arme, jusqu'à la mort (annexe A).</summary>
        Loaned = 2,
    }

    /// <summary>Une case du sélecteur d'armes.</summary>
    public readonly struct WeaponSlot
    {
        public WeaponSlot(WeaponId weapon, WeaponAccess access, int unlockLevel, int magazine, int reserve)
        {
            (Weapon, Access, UnlockLevel, Magazine, Reserve) = (weapon, access, unlockLevel, magazine, reserve);
        }

        public WeaponId Weapon { get; }
        public WeaponAccess Access { get; }
        public int UnlockLevel { get; }
        public int Magazine { get; }

        /// <summary>Réserve, −1 si illimitée (pistolet).</summary>
        public int Reserve { get; }
    }

    /// <summary>Marqueur d'objet au sol avec sa distance (annexe C). Dans le cadre, <see cref="Screen"/>
    /// est sa position projetée (−1 à 1) ; sinon c'est celle d'une flèche de bord orientée par
    /// <see cref="Direction"/>.</summary>
    public readonly struct PickupMarker
    {
        public PickupMarker(PickupType type, int distanceMeters, bool onScreen, Vector2 screen, Vector2 direction)
        {
            (Type, DistanceMeters, OnScreen, Screen, Direction) = (type, distanceMeters, onScreen, screen, direction);
        }

        public PickupType Type { get; }
        public int DistanceMeters { get; }
        public bool OnScreen { get; }
        public Vector2 Screen { get; }
        public Vector2 Direction { get; }
    }

    /// <summary>
    /// Ce que le HUD de combat affiche en plus de <see cref="HudModel"/> (annexe C) : sélecteur des
    /// trois armes, zoom, marqueurs d'objets avec leur distance, vague, entracte et robots restants.
    /// Tableaux alloués une fois : une image n'alloue rien. Messages brefs et meilleurs kills :
    /// <see cref="StreakFeed"/>.
    /// </summary>
    public sealed class CombatHud
    {
        private static readonly WeaponId[] Order = { WeaponId.Pistol, WeaponId.AssaultRifle, WeaponId.SniperRifle };

        private readonly BalanceConfig _config;
        private readonly PresentationSettings _settings;
        private readonly GameSimulation _sim;
        private readonly WeaponSlot[] _weapons = new WeaponSlot[3];
        private PickupMarker[] _markers = new PickupMarker[4];
        public CombatHud(BalanceConfig config, PresentationSettings settings, GameSimulation simulation)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _sim = simulation ?? throw new ArgumentNullException(nameof(simulation));
        }

        /// <summary>Pistolet, fusil d'assaut, fusil de précision, dans cet ordre.</summary>
        public IReadOnlyList<WeaponSlot> Weapons => _weapons;

        public WeaponId Equipped => _sim.Weapon;

        public bool IsSwitching => _sim.IsSwitchingWeapon;

        /// <summary>Bouton de zoom : l'arme en main en a un (fusil de précision).</summary>
        public bool ZoomAvailable => _config.Weapons[_sim.Weapon].SpreadZoomedDegrees.HasValue;

        public bool Zoomed => _sim.ZoomFactor > 1f;

        /// <summary>Marqueurs des objets au sol : les <see cref="MarkerCount"/> premiers seulement.</summary>
        public IReadOnlyList<PickupMarker> Markers => _markers;

        public int MarkerCount { get; private set; }

        /// <summary>Rang du groupe dans la série, à partir de 1 ; 0 avant le premier.</summary>
        public int Wave => _sim.Wave;

        /// <summary>Secondes, arrondies vers le haut, avant le groupe suivant ; 0 hors entracte.</summary>
        public int NextWaveSeconds => (int)MathF.Ceiling(_sim.NextGroupSeconds);

        public int RobotsLeft { get; private set; }

        /// <summary>À chaque image, après les pas de simulation.</summary>
        public void Update(Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum)
        {
            for (int i = 0; i < _weapons.Length; i++)
            {
                WeaponId weapon = Order[i];
                WeaponAccess access = Contains(_sim.UnlockedWeapons, weapon) ? WeaponAccess.Unlocked
                    : _sim.HasWeapon(weapon) ? WeaponAccess.Loaned : WeaponAccess.Locked;
                _weapons[i] = new WeaponSlot(weapon, access, _config.Weapons[weapon].UnlockLevel, _sim.MagazineOf(weapon), _sim.ReserveOf(weapon) ?? -1);
            }

            int left = 0;
            IReadOnlyList<Robot> robots = _sim.Robots;
            for (int i = 0; i < robots.Count; i++)
            {
                left += robots[i].State == RobotState.Destroyed ? 0 : 1;
            }

            RobotsLeft = left;
            PlaceMarkers(cameraPosition, cameraRotation, frustum);
        }

        private static bool Contains(IReadOnlyList<WeaponId> list, WeaponId weapon)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == weapon)
                {
                    return true;
                }
            }

            return false;
        }

        private void PlaceMarkers(Vector3 eye, Quaternion rotation, ViewFrustum frustum)
        {
            IReadOnlyList<PickupEvent> pickups = _sim.Pickups;
            if (pickups.Count > _markers.Length)
            {
                // Rare : plus d'objets que jamais vus ; la seule allocation, une fois.
                Array.Resize(ref _markers, pickups.Count);
            }

            for (int i = 0; i < pickups.Count; i++)
            {
                Vector3 position = pickups[i].Position;
                int distance = (int)MathF.Round(Vector2.Distance(new Vector2(eye.X, eye.Z), new Vector2(position.X, position.Z)));
                bool onScreen = ScreenProjection.TryProject(eye, rotation, frustum, position, out Vector2 screen);
                EdgeArrow arrow = onScreen ? default : ScreenProjection.ArrowTo(eye, rotation, frustum, position, _settings.ArrowEdgeMargin);
                _markers[i] = new PickupMarker(pickups[i].Type, distance, onScreen, onScreen ? screen : arrow.Position, arrow.Direction);
            }

            MarkerCount = pickups.Count;
        }
    }
}
