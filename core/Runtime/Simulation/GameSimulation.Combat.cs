using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Spawning;

namespace Game.Core.Simulation
{
    /// <content>
    /// Le combat d'un pas, avant l'avancée du cycle des groupes ; la mort est traitée en fin de pas. Ordre fixe :
    /// <list type="number">
    /// <item>armes du joueur (<see cref="PlayerShot.Step"/>) ; les cibles sont les robots vulnérables
    /// (ni détruits, ni au début de leur Arrivée) ;</item>
    /// <item>dégâts au robot touché, arrondis à l'entier le plus proche, la demie vers le haut, 1 au moins ;</item>
    /// <item><see cref="RobotSystem.Tick"/>, avec le joueur local pour seule cible ;</item>
    /// <item>événements des robots, dans l'ordre : un tir touche si la ligne est dégagée et la cible à
    /// portée ; un robot détruit rapporte ses points (score affiché de la série) et, si la rencontre
    /// est créditée, des points enregistrés et de l'expérience prédite ; un niveau gagné débloque
    /// aussitôt ses armes ;</item>
    /// <item>« à couvert » : aucun robot non détruit n'a de ligne dégagée de son canon à la caméra
    /// (vrai sans robot) ;</item>
    /// <item>vie (<c>PlayerHealth.Tick</c>) ;</item>
    /// <item>objets (<see cref="PickupDirector.Tick"/>) et leurs effets : trousse (part de vie
    /// <c>medkit.heal_fraction</c>), munitions, arme prêtée.</item>
    /// </list>
    /// Niveau D (ADR 0016, points 6 à 8) : la vie se régénère sans condition de couverture (même délai,
    /// même rythme, même plafond) ; les dégâts de chaque tir de robot sont multipliés par
    /// <c>tier_d.robot_damage_multiplier</c>, avec le même arrondi que les dégâts aux robots ; les objets
    /// sont posés à la distance intérieure et ramassés au réticule (<see cref="PickupAimProgress"/>).
    /// </content>
    public sealed partial class GameSimulation
    {
        private readonly List<ShotTarget> _targets = new List<ShotTarget>();
        private readonly List<RobotPlayerView> _views = new List<RobotPlayerView> { default };
        private readonly List<PickupPlayerState> _pickupPlayers = new List<PickupPlayerState>();
        private readonly List<PickupEvent> _pickupEvents = new List<PickupEvent>();
        private PlayerArsenal _arsenal = null!;
        private PickupDirector _pickups = null!;
        private WeaponId _shotWeapon;
        private bool _shotWeakPoint;

        /// <summary>Vrai si aucun robot non détruit n'a de ligne dégagée vers la caméra (section 4).</summary>
        public bool InCover { get; private set; } = true;

        public WeaponId Weapon => _arsenal.Equipped;

        /// <summary>Balles dans le chargeur de l'arme équipée.</summary>
        public int Magazine => _arsenal.Magazine(_arsenal.Equipped);

        /// <summary>Munitions en réserve de l'arme équipée, <c>null</c> si la réserve est illimitée.</summary>
        public int? Reserve => _arsenal.Reserve(_arsenal.Equipped);

        /// <summary>Dispersion du prochain tir, en degrés.</summary>
        public float SpreadDegrees => _arsenal.SpreadDegrees;

        public bool IsReloading => _arsenal.IsReloading;

        public bool IsSwitchingWeapon => _arsenal.IsSwitching;

        /// <summary>Grossissement courant : celui de l'arme équipée si le zoom est actif, 1 sinon.</summary>
        public float ZoomFactor => _arsenal.ZoomFactor;

        /// <summary>Objets présents, sous la forme de leur événement d'apparition.</summary>
        public IReadOnlyList<PickupEvent> Pickups => _pickups.Active;

        public int PickupsCollected { get; private set; }

        /// <summary>Niveau D : avancement, de 0 à 1, du ramassage au réticule de l'objet visé (le plus
        /// avancé s'il y en a plusieurs), 0 si aucun objet n'est visé. Toujours 0 aux niveaux A, B et C.</summary>
        public float PickupAimProgress => _pickups.AimProgress;

        /// <summary>Vrai si l'arme est débloquée ou prêtée.</summary>
        public bool HasWeapon(WeaponId weapon) => _arsenal.IsAvailable(weapon);

        /// <summary>Balles dans le chargeur de cette arme.</summary>
        public int MagazineOf(WeaponId weapon) => _arsenal.Magazine(weapon);

        /// <summary>Munitions en réserve de cette arme, <c>null</c> si la réserve est illimitée.</summary>
        public int? ReserveOf(WeaponId weapon) => _arsenal.Reserve(weapon);

        /// <summary>Arrondi des dégâts d'une balle : entier le plus proche, la demie vers le haut,
        /// et 1 au moins pour une balle qui touche. La vie des robots est entière.</summary>
        public static int RoundDamage(float damage)
        {
            return damage > 0f ? Math.Max(1, (int)MathF.Floor(damage + 0.5f)) : 0;
        }

        partial void InitCombat()
        {
            _arsenal = new PlayerArsenal(_config.Weapons, Level);
            _pickups = _tierD == null
                ? new PickupDirector(_config, _config.Pickups.PlacementRetrySeconds)
                : new PickupDirector(_config, _config.Pickups.PlacementRetrySeconds, _tierD.PickupAimSeconds);
            _pickupPlayers.Add(new PickupPlayerState { UnlockedWeapons = UnlockedWeapons });
            _player.LentWeaponsLost += _arsenal.OnPlayerDeath;
        }

        partial void OnGroupStarted(Encounter encounter) => _pickups.BeginGroup(encounter.Pickups);

        partial void OnLevelGained(int level) => _arsenal.SetPlayerLevel(level);

        partial void StepFight(in PlayerInput input, bool active)
        {
            var camera = new Pose(_pose.Position, _pose.Rotation);
            IReadOnlyList<Robot> robots = _robots.Robots;
            _targets.Clear();
            for (int i = 0; i < robots.Count; i++)
            {
                _targets.Add(TargetOf(robots[i]));
            }

            if (PlayerShot.Step(_arsenal, Dt, input.ToWeaponInput(), camera, _random, _geometry, _targets, out FiredShot shot))
            {
                ApplyPlayerShot(shot, active);
            }

            if (robots.Count > 0)
            {
                _views[0] = new RobotPlayerView(_options.LocalPlayerId, camera.Position, _player.Health.CanPlay);
                _robots.Tick(Dt, _geometry, _views, _threat, _encounterRandom);
            }

            for (int i = 0; i < _robotEvents.Count; i++)
            {
                ApplyRobotEvent(_robotEvents[i], camera.Position, active);
            }

            _robotEvents.Clear();
            RefreshCover();
            if (_died)
            {
                // La récupération commence au pas suivant la mort : elle dure exactement sa durée.
                InCover = true;
            }
            else
            {
                // Point d'entrée de l'escouade, avec la vie de relève de balance/ (ADR 0002). En solo il
                // n'y a pas de coéquipier : distance infinie, la relève n'a jamais lieu.
                _player.Health.Tick(Dt, InCover || _tierD != null, float.PositiveInfinity, _config.Player.ReviveHealth);
            }

            StepPickups(camera);
        }

        /// <summary>« À couvert » : aucun robot non détruit n'a de ligne dégagée de son canon à la caméra.
        /// Recalculé à la fin du combat de chaque pas, et dès qu'un groupe apparaît.</summary>
        partial void RefreshCover()
        {
            IReadOnlyList<Robot> robots = _robots.Robots;
            Vector3 camera = _pose.Position;
            InCover = true;
            for (int i = 0; i < robots.Count && InCover; i++)
            {
                InCover = robots[i].State == RobotState.Destroyed || !_geometry.IsLineClear(robots[i].Muzzle, camera);
            }
        }

        private ShotTarget TargetOf(Robot robot)
        {
            RobotsConfig rules = _config.Robots;
            bool vulnerable = robot.State != RobotState.Destroyed
                && (robot.State != RobotState.Arriving || robot.StateSeconds >= rules.ArrivalInvulnerableSeconds - TimeEpsilon);
            return ShotTarget.FromRobot(robot, vulnerable);
        }

        private void ApplyPlayerShot(in FiredShot shot, bool active)
        {
            _shots += active ? 1 : 0;
            ShotResult result = shot.Result;
            bool hitRobot = result.Kind == ShotHitKind.Robot;
            Emit(new GameEvent(
                GameEventKind.PlayerShot, _step, hitRobot ? result.RobotId : 0u, 0, (int)result.Kind, result.WeakPoint, shot.Weapon, shot.Origin, shot.Direction, result.Distance));
            Robot? robot = hitRobot ? _robots.Find(result.RobotId) : null;
            if (robot == null)
            {
                return;
            }

            int before = robot.Health;
            _shotWeapon = shot.Weapon;
            _shotWeakPoint = result.WeakPoint;
            if (_robots.ApplyDamage(robot.Id, RoundDamage(result.Damage), _options.LocalPlayerId))
            {
                Emit(new GameEvent(
                    GameEventKind.RobotHit, _step, robot.Id, before - robot.Health, robot.Health, result.WeakPoint, shot.Weapon, result.Point));
            }
        }

        private void ApplyRobotEvent(in RobotEvent robotEvent, Vector3 camera, bool active)
        {
            uint id = robotEvent.RobotId;
            switch (robotEvent.Kind)
            {
                case RobotEventKind.Arrived:
                    Emit(new GameEvent(GameEventKind.RobotArrived, _step, id));
                    break;
                case RobotEventKind.AimStarted:
                    Emit(new GameEvent(GameEventKind.RobotAimStarted, _step, id, position: _robots.Find(id)?.Muzzle ?? default));
                    break;
                case RobotEventKind.AimInterrupted:
                    Emit(new GameEvent(GameEventKind.RobotAimInterrupted, _step, id, detail: (int)robotEvent.Reason));
                    break;
                case RobotEventKind.Fired:
                    ApplyRobotShot(robotEvent, camera, active);
                    break;
                default:
                    ApplyRobotDestroyed(id);
                    break;
            }
        }

        private void ApplyRobotShot(in RobotEvent shot, Vector3 camera, bool active)
        {
            RobotShotOutcome outcome = !shot.LineClear ? RobotShotOutcome.Blocked
                : shot.InRange ? RobotShotOutcome.Hit : RobotShotOutcome.OutOfRange;
            bool applied = shot.Hits && _player.Health.CanPlay;
            int amount = _tierD == null ? shot.Amount : RoundDamage(shot.Amount * _tierD.RobotDamageMultiplier);
            Vector3 toCamera = camera - shot.Muzzle;
            float length = toCamera.Length();
            toCamera = length > 0f ? toCamera / length : Vector3.Zero;
            Emit(new GameEvent(GameEventKind.RobotShot, _step, shot.RobotId, amount, (int)outcome, applied, position: shot.Muzzle, direction: toCamera));
            if (!applied)
            {
                return;
            }

            _player.Health.ApplyDamage(amount);
            _damageTaken += active ? amount : 0;
            Emit(new GameEvent(GameEventKind.PlayerDamaged, _step, shot.RobotId, amount, Health, position: shot.Muzzle, direction: -toCamera));
        }

        private void ApplyRobotDestroyed(uint id)
        {
            Robot robot = _robots.Find(id)!;
            int points = ScoreRobot(robot.Type);
            _kills.Add(new EncounterKill { RobotId = id, Weapon = _shotWeapon, WeakPoint = _shotWeakPoint, AtMs = StepsToMs(_encounterSteps) });
            Emit(new GameEvent(
                GameEventKind.RobotDestroyed, _step, id, points, (int)robot.Type, _shotWeakPoint, _shotWeapon, robot.Position));
            FlushLevelEvents();
        }

        private void StepPickups(in Pose camera)
        {
            PickupPlayerState state = _pickupPlayers[0];
            state.IsAlive = _player.Health.CanPlay;
            state.Health = Health;
            state.Position = camera.Position;
            state.Aim = camera.Forward;
            IReadOnlyList<WeaponConfig> weapons = _config.Weapons.All;
            for (int i = 0; i < weapons.Count; i++)
            {
                WeaponId id = weapons[i].Id;
                state.SetReserve(id, _arsenal.Reserve(id) ?? 0);
                state.SetLoaned(id, _arsenal.IsLoaned(id));
            }

            _pickups.Tick(Dt, _pickupPlayers, _geometry, _random, _pickupEvents);
            for (int i = 0; i < _pickupEvents.Count; i++)
            {
                ApplyPickupEvent(_pickupEvents[i]);
            }

            _pickupEvents.Clear();
        }

        private void ApplyPickupEvent(in PickupEvent pickup)
        {
            GameEventKind kind = pickup.Kind == PickupEventKind.Spawned ? GameEventKind.PickupSpawned
                : pickup.Kind == PickupEventKind.Despawned ? GameEventKind.PickupDespawned
                : GameEventKind.PickupCollected;
            Emit(new GameEvent(
                kind, _step, pickup.PickupId, pickup.LoanAmmo, (int)pickup.Type, pickup.Weapon.HasValue, pickup.Weapon ?? default, pickup.Position));
            if (pickup.Kind != PickupEventKind.PickedUp)
            {
                return;
            }

            PickupsCollected++;
            int before = Health;
            if (pickup.Type == PickupType.Medkit && _player.Health.Heal(_config.Pickups.MedkitHealFraction))
            {
                Emit(new GameEvent(GameEventKind.PlayerHealed, _step, pickup.PickupId, Health - before, Health));
            }
            else if (pickup.Type == PickupType.AmmoCrate)
            {
                _arsenal.AddAmmoCrate();
            }
            else if (pickup.Weapon is WeaponId loaned && pickup.LoanAmmo > 0)
            {
                _arsenal.LoanWeapon(loaned, pickup.LoanAmmo);
            }
        }
    }
}
