using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Net.Match;

namespace Game.Net.Tests.Squad
{
    /// <summary>Un robot tel que le voit un téléphone, dans son repère local.</summary>
    internal readonly struct SeenRobot
    {
        public SeenRobot(uint id, RobotType type, Vector3 position, RobotState state, uint targetSeat, float aim)
        {
            Aim = aim;
            Id = id;
            Type = type;
            Position = position;
            State = state;
            TargetSeat = targetSeat;
        }

        public uint Id { get; }

        public RobotType Type { get; }

        public Vector3 Position { get; }

        public RobotState State { get; }

        public uint TargetSeat { get; }

        /// <summary>Avancement de la visée, de 0 à 1.</summary>
        public float Aim { get; }
    }

    /// <summary>
    /// Le joueur simulé d'escouade d'un téléphone, dans son repère LOCAL : il vise le centre du robot
    /// visible le plus proche, avec un temps de réaction et une erreur de visée, et tire au pistolet (cadence et rechargement de <see cref="PlayerArsenal"/>, touche
    /// par <see cref="ShotResolver"/>), s'accroupit derrière le muret quand un robot le vise, répond à
    /// chaque tir de robot par sa ligne de vue locale, va relever le coéquipier à terre dont il est le
    /// plus proche. Tout ce qui part passe par <see cref="SquadFrames.ToSquad(PlayerStateMessage, SquadTransform)"/>
    /// et <see cref="SquadFrames.ToSquad(ShotClaimMessage, SquadTransform)"/> ; tout ce qui arrive, par
    /// <c>SquadFrames.ToLocal</c>. Le joueur « imprudent » ne se met jamais à couvert.
    /// </summary>
    internal sealed class SquadBot
    {
        private const float WalkSpeed = 1.4f;
        private const float ReviveStop = 1.0f;

        /// <summary>En deçà, il s'accroupit : le rayon de relève (2 m, balance/player.json) est atteint même à travers le muret.</summary>
        private const float ReviveCrouch = 1.6f;
        private const float AimErrorRadians = 0.12f;

        /// <summary>Un joueur humain met un temps à viser une nouvelle cible et ne tire pas à la cadence maximale.</summary>
        private const float ReactionSeconds = 0.8f;
        private const float TriggerIntervalSeconds = 1.0f;

        /// <summary>Avancement de la visée d'un robot à partir duquel le joueur se met à couvert (comme <c>SimulatedPlayer</c>).</summary>
        private const float TakeCoverAtAim = 0.4f;

        private readonly SquadPhone _phone;
        private readonly BalanceConfig _config;
        private readonly PlayerArsenal _arsenal;
        private readonly SeededRandom _random;
        private Vector3 _home;
        private readonly List<ShotTarget> _targets = new List<ShotTarget>();
        private uint? _target;
        private float _onTarget;
        private float _sincePress = TriggerIntervalSeconds;
        private uint _tick;

        public SquadBot(SquadPhone phone, BalanceConfig config, IWorldGeometry squadGeometry, Vector3 homeInSquad, ulong seed)
        {
            _phone = phone;
            _config = config;
            ToSquad = phone.Frame.LocalToSquad;
            ToLocal = ToSquad.Inverse();
            Geometry = new LocalGeometry((Game.Core.Testing.FakeWorldGeometry)squadGeometry, ToSquad);
            _arsenal = new PlayerArsenal(config.Weapons, 1);
            _random = new SeededRandom(seed);
            Feet = _home = ToLocal.Apply(homeInSquad);
        }

        public SquadTransform ToSquad { get; }

        public SquadTransform ToLocal { get; }

        public LocalGeometry Geometry { get; }

        public Vector3 Feet { get; private set; }

        public bool Crouched { get; private set; }

        public bool Careless { get; private set; }

        /// <summary>Consigne du scénario : rester accroupi sans tirer.</summary>
        public bool HoldFire { get; set; }

        public int Shots { get; private set; }

        public int Hits { get; private set; }

        public int Blocked { get; private set; }

        public int Exposed { get; private set; }

        public Vector3 Camera => Feet + new Vector3(0, Crouched ? SquadArena.CrouchedEye : SquadArena.StandingEye, 0);

        /// <summary>Rend ce joueur imprudent : il se tient debout à découvert en <paramref name="spotInSquad"/>
        /// et ne se met jamais à couvert.</summary>
        public void Expose(Vector3 spotInSquad)
        {
            Careless = true;
            Feet = _home = ToLocal.Apply(spotInSquad);
        }

        /// <summary>Un pas de 1/30 s. <paramref name="mates"/> : caméras des coéquipiers par siège, repère local.</summary>
        public void Step(float dt, IReadOnlyList<SeenRobot> robots, IReadOnlyDictionary<uint, Vector3> mates)
        {
            _tick++;
            AnswerFire();
            bool alive = _phone.OwnStatus == PlayerStatus.Alive;
            Vector3 goal = _home;
            bool reviving = alive && Revive(mates, out goal);
            Vector3 to = new Vector3(goal.X - Feet.X, 0, goal.Z - Feet.Z);
            float stop = reviving ? ReviveStop : 0.05f;
            if (alive && to.Length() > stop)
            {
                Vector3 next = Feet + (Vector3.Normalize(to) * System.Math.Min(WalkSpeed * dt, to.Length() - stop));
                Feet = Geometry.IsWalkable(next) ? next : Feet;
            }

            bool threatened = robots.Any(r => r.State == RobotState.Aiming && r.TargetSeat == _phone.Seat && r.Aim >= TakeCoverAtAim);
            Crouched = alive && !Careless && (HoldFire || threatened || (reviving && to.Length() <= ReviveCrouch)); // relève à couvert, à portée
            SeenRobot? target = alive && !Crouched ? Nearest(robots) : null;
            _onTarget = target?.Id == _target ? _onTarget + dt : 0;
            _target = target?.Id;
            _sincePress += dt;
            Vector3 aim = target.HasValue ? Aim(target.Value) : Vector3.UnitZ;
            bool press = target.HasValue && _onTarget >= ReactionSeconds && _sincePress >= TriggerIntervalSeconds;
            _sincePress = press ? 0 : _sincePress;
            if (_arsenal.Tick(dt, new WeaponInput(press, press, false, null, false)) && target.HasValue)
            {
                Fire(aim, robots);
            }

            var state = new PlayerStateMessage
            {
                Tick = _tick, Position = Camera, Rotation = Quaternion.CreateFromYawPitchRoll(System.MathF.Atan2(aim.X, aim.Z), 0, 0), Weapon = _arsenal.Equipped,
            };
            PlayerStateMessage squad = SquadFrames.ToSquad(state, ToSquad);
            squad.InCover = Crouched; // ToSquad ne recopie pas in_cover (ADR 0008, point 2) : voir le compte rendu de #23
            _phone.Transport.Send(squad);
        }

        /// <summary>Section 5 : le téléphone visé teste sa ligne de vue locale et déclare touché ou bloqué.</summary>
        private void AnswerFire()
        {
            while (_phone.IncomingFire.Count > 0)
            {
                RobotFireIntentMessage intent = SquadFrames.ToLocal(_phone.IncomingFire.Dequeue(), ToLocal);
                bool blocked = !Geometry.IsLineClear(intent.Muzzle, Camera);
                Blocked += blocked ? 1 : 0;
                Exposed += blocked ? 0 : 1;
                _phone.Transport.Send(new DamageReportMessage { RobotId = intent.RobotId, ShotSeq = intent.ShotSeq, Blocked = blocked });
            }
        }

        /// <summary>Vrai si ce joueur est, d'après ce qu'il voit, le plus proche d'un coéquipier à terre.</summary>
        private bool Revive(IReadOnlyDictionary<uint, Vector3> mates, out Vector3 goal)
        {
            goal = _home;
            foreach (KeyValuePair<uint, PlayerStatus> s in _phone.Status.Where(s => s.Value == PlayerStatus.Downed && s.Key != _phone.Seat))
            {
                if (!mates.TryGetValue(s.Key, out Vector3 downed))
                {
                    continue;
                }

                float mine = Horizontal(Feet, downed);
                bool nearest = mates.Where(m => m.Key != s.Key && Status(m.Key) == PlayerStatus.Alive).All(m => Horizontal(m.Value, downed) >= mine);
                if (nearest)
                {
                    goal = downed;
                    return true;
                }
            }

            return false;
        }

        private static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

        private PlayerStatus Status(uint seat) => _phone.Status.TryGetValue(seat, out PlayerStatus s) ? s : PlayerStatus.Alive;

        private SeenRobot? Nearest(IReadOnlyList<SeenRobot> robots)
        {
            SeenRobot? best = null;
            foreach (SeenRobot r in robots)
            {
                Vector3 center = RobotBody.CenterOf(_config.Robots[r.Type], r.Position);
                if (r.State != RobotState.Destroyed && Geometry.IsLineClear(Camera, center)
                    && (best == null || Vector3.Distance(Camera, r.Position) < Vector3.Distance(Camera, best.Value.Position)))
                {
                    best = r;
                }
            }

            return best;
        }

        private Vector3 Aim(SeenRobot robot)
        {
            Vector3 point = RobotBody.CenterOf(_config.Robots[robot.Type], robot.Position);
            Vector3 error = new Vector3(_random.NextFloat() - 0.5f, _random.NextFloat() - 0.5f, _random.NextFloat() - 0.5f) * (2 * AimErrorRadians);
            return Vector3.Normalize(Vector3.Normalize(point - Camera) + error);
        }

        private void Fire(Vector3 direction, IReadOnlyList<SeenRobot> robots)
        {
            Shots++;
            _targets.Clear();
            foreach (SeenRobot r in robots)
            {
                _targets.Add(ShotTarget.FromRobot(r.Id, r.Position, _config.Robots[r.Type], r.State != RobotState.Destroyed));
            }

            WeaponConfig weapon = _config.Weapons[_arsenal.Equipped];
            ShotResult hit = ShotResolver.Resolve(Geometry, Camera, direction, _config.Weapons.MaxShotDistanceMeters, _targets, _config.Weapons, weapon);
            if (hit.Kind != ShotHitKind.Robot)
            {
                return;
            }

            Hits++;
            var claim = new ShotClaimMessage
            {
                Weapon = weapon.Id, Origin = Camera, Direction = direction, RobotId = hit.RobotId, WeakPoint = hit.WeakPoint, Distance = hit.Distance,
            };
            _phone.Transport.Send(SquadFrames.ToSquad(claim, ToSquad));
        }
    }
}
