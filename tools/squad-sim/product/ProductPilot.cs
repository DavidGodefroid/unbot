using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Spawning;
using Game.Net.Tests.Squad;

namespace Game.App.SquadBench
{
    /// <summary>
    /// Ce que fait la personne qui tient le téléphone, et rien d'autre : où elle se tient, où elle vise,
    /// quand elle appuie sur la détente, quand elle s'accroupit. Elle ne voit que ce que la
    /// <see cref="SquadSession"/> du produit lui montre (robots et coéquipiers dans le repère local, vie,
    /// objets au sol) et lit sa géométrie locale ; tout le reste (tirs, dispersion, déclarations, réponses
    /// aux tirs, ramassage, hôte) est le produit. Mêmes réglages humains que l'ancien <c>SquadBot</c> :
    /// réaction 0,8 s, une pression par seconde, erreur de visée de 0,12 rad, à couvert quand un robot
    /// la vise à 40 %, relève du coéquipier à terre dont elle est la plus proche.
    /// </summary>
    internal sealed class ProductPilot
    {
        private const float WalkSpeed = 1.4f;
        private const float ReviveStop = 1.0f;
        private const float ReviveCrouch = 1.6f;
        private const float AimErrorRadians = 0.12f;
        private const float ReactionSeconds = 0.8f;
        private const float TriggerIntervalSeconds = 1.0f;
        private const float TakeCoverAtAim = 0.4f;

        /// <summary>Elle va chercher un objet utile à moins de cette distance de sa place.</summary>
        private const float PickupReach = 8f;

        private readonly ProductPhone _phone;
        private readonly SeededRandom _random;
        private Vector3 _home;
        private uint? _target;
        private float _onTarget;
        private float _sincePress = TriggerIntervalSeconds;

        public ProductPilot(ProductPhone phone, Vector3 homeInSquad, ulong seed)
        {
            _phone = phone;
            _random = new SeededRandom(seed);
            Feet = _home = phone.ToSquad.Inverse().Apply(homeInSquad);
        }

        public Vector3 Feet { get; private set; }

        public bool Crouched { get; private set; }

        public bool Careless { get; private set; }

        /// <summary>Consigne du scénario : rester accroupi sans tirer.</summary>
        public bool HoldFire { get; set; }

        public int Presses { get; private set; }

        public Vector3 Eye => Feet + new Vector3(0, Crouched ? SquadArena.CrouchedEye : SquadArena.StandingEye, 0);

        /// <summary>Debout à découvert en <paramref name="spotInSquad"/>, jamais à couvert.</summary>
        public void Expose(Vector3 spotInSquad)
        {
            Careless = true;
            Feet = _home = _phone.ToSquad.Inverse().Apply(spotInSquad);
        }

        /// <summary>Décide le pas suivant d'après ce que la session a montré au pas précédent.</summary>
        public (Pose Camera, WeaponInput Input) Decide(float dt)
        {
            SquadSession session = _phone.Session;
            bool alive = session.OwnStatus == PlayerStatus.Alive;
            Vector3 goal = _home;
            bool reviving = alive && Revive(session, out goal);
            if (alive && !reviving && !HoldFire)
            {
                goal = Pickup(session) ?? goal;
            }

            Vector3 to = new Vector3(goal.X - Feet.X, 0, goal.Z - Feet.Z);
            float stop = reviving ? ReviveStop : 0.05f;
            if (alive && to.Length() > stop)
            {
                Vector3 step = Vector3.Normalize(to) * Math.Min(WalkSpeed * dt, to.Length() - stop);
                Vector3 alongX = Feet + new Vector3(step.X, 0, 0), alongZ = Feet + new Vector3(0, 0, step.Z);
                Feet = _phone.Geometry.IsWalkable(Feet + step) ? Feet + step // sinon elle longe l'obstacle
                    : _phone.Geometry.IsWalkable(alongX) && step.X != 0 ? alongX : _phone.Geometry.IsWalkable(alongZ) ? alongZ : Feet;
            }

            bool threatened = session.Robots.Any(r => r.Pose.State == RobotState.Aiming && r.Pose.TargetSeat == session.LocalSeat && r.Pose.AimProgress >= TakeCoverAtAim);
            Crouched = alive && !Careless && (HoldFire || threatened || (reviving && to.Length() <= ReviveCrouch));
            SquadRobotView? target = alive && !Crouched ? Nearest(session) : null;
            _onTarget = target?.Pose.RobotId == _target ? _onTarget + dt : 0;
            _target = target?.Pose.RobotId;
            _sincePress += dt;
            Vector3 aim = target.HasValue ? Aim(target.Value) : Vector3.UnitZ;
            bool press = target.HasValue && _onTarget >= ReactionSeconds && _sincePress >= TriggerIntervalSeconds;
            _sincePress = press ? 0 : _sincePress;
            Presses += press ? 1 : 0;
            return (new Pose(Eye, Look(aim)), new WeaponInput(press, press));
        }

        /// <summary>Rotation dont l'axe avant (+Z, <see cref="Pose.Forward"/>) est <paramref name="direction"/>.</summary>
        public static Quaternion Look(Vector3 direction)
        {
            Vector3 d = Vector3.Normalize(direction);
            return Quaternion.CreateFromYawPitchRoll(MathF.Atan2(d.X, d.Z), -MathF.Asin(Math.Clamp(d.Y, -1f, 1f)), 0);
        }

        /// <summary>Vrai si elle est, d'après ce qu'elle voit, la plus proche d'un coéquipier à terre.</summary>
        private bool Revive(SquadSession session, out Vector3 goal)
        {
            goal = _home;
            foreach (SquadTeammateView downed in session.Teammates.Where(t => t.Status == PlayerStatus.Downed))
            {
                float mine = Horizontal(Feet, downed.Camera);
                if (session.Teammates.Where(t => t.Seat != downed.Seat && t.Status == PlayerStatus.Alive).All(t => Horizontal(t.Camera, downed.Camera) >= mine))
                {
                    goal = downed.Camera;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Objet au sol utile, près de sa place : elle y va.</summary>
        private Vector3? Pickup(SquadSession session)
        {
            foreach (PickupEvent item in session.Pickups.OrderBy(p => Horizontal(p.Position, _home)))
            {
                bool useful = item.Type == PickupType.Medkit ? session.Health < _phone.Config.Player.MaxHealth
                    : item.Type != PickupType.AmmoCrate || _phone.Config.Weapons.All.Any(w => session.Arsenal.IsAvailable(w.Id) && session.Arsenal.ReserveFraction(w.Id) < 1f);
                if (useful && Horizontal(item.Position, _home) <= PickupReach)
                {
                    return item.Position;
                }
            }

            return null;
        }

        private static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

        private SquadRobotView? Nearest(SquadSession session)
        {
            SquadRobotView? best = null;
            foreach (SquadRobotView r in session.Robots)
            {
                Vector3 center = RobotBody.CenterOf(_phone.Config.Robots[r.Type], r.Pose.Position);
                if (r.Pose.State != RobotState.Destroyed && r.Health != 0 && _phone.Geometry.IsLineClear(Eye, center)
                    && (best == null || Vector3.Distance(Eye, r.Pose.Position) < Vector3.Distance(Eye, best.Value.Pose.Position)))
                {
                    best = r;
                }
            }

            return best;
        }

        private Vector3 Aim(SquadRobotView robot)
        {
            Vector3 point = RobotBody.CenterOf(_phone.Config.Robots[robot.Type], robot.Pose.Position);
            Vector3 error = new Vector3(_random.NextFloat() - 0.5f, _random.NextFloat() - 0.5f, _random.NextFloat() - 0.5f) * (2 * AimErrorRadians);
            return Vector3.Normalize(Vector3.Normalize(point - Eye) + error);
        }
    }
}
