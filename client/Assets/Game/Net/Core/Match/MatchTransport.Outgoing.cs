using System;
using System.Collections.Generic;
using System.Threading;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Ce que l'ADR 0008 change aux messages envoyés, sans que la simulation ait à le savoir :
    /// <list type="bullet">
    /// <item><c>PlayerState</c> part avec son <c>in_cover</c> et sans siège (le serveur le remplit).</item>
    /// <item>Les robots de l'hôte partent en <c>CompactRobotSnapshot</c> (code 18) : ceux qui ont
    /// changé depuis l'envoi précédent (comparés une fois arrondis), et tous une fois par seconde,
    /// après chaque connexion ou reconnexion et quand le joueur local devient l'hôte.</item>
    /// <item><c>ShotClaim.shot_seq</c> est renuméroté à partir de 1 à chaque connexion au socket.</item>
    /// </list>
    /// </summary>
    public sealed partial class MatchTransport
    {
        /// <summary>Période des envois complets de robots (ADR 0008, point 9).</summary>
        public const double FullRobotsPeriodSeconds = 1.0;

        private readonly Dictionary<uint, RobotKey> _sentRobots = new Dictionary<uint, RobotKey>();
        private double _lastFullRobots = double.NegativeInfinity;
        private int _fullRobotsDue = 1;
        private int _shotSeq;

        /// <summary>
        /// Siège d'un joueur, pour traduire <c>RobotPoseData.TargetUserId</c> en <c>target_seat</c>
        /// quand la simulation n'a pas rempli <c>TargetSeat</c>. Sans fonction, ou pour un joueur
        /// inconnu, la cible part à 0 (aucune).
        /// </summary>
        public Func<string, uint> SeatOfUser { get; set; }

        private void NewConnection()
        {
            Interlocked.Exchange(ref _shotSeq, 0);
            ForceFullRobots();
        }

        private void ForceFullRobots() => Interlocked.Exchange(ref _fullRobotsDue, 1);

        /// <summary>Forme envoyée d'un message de la simulation.</summary>
        private IMatchMessage Outgoing(IMatchMessage message)
        {
            switch (message)
            {
                case PlayerStateMessage state when state.Seat != 0:
                    return new PlayerStateMessage
                    {
                        Tick = state.Tick, Position = state.Position, Rotation = state.Rotation, Weapon = state.Weapon, Status = state.Status,
                        InCover = state.InCover, PositionCm = state.PositionCm, YawCdeg = state.YawCdeg, PitchCdeg = state.PitchCdeg,
                    }; // le siège est rempli par le serveur
                case RobotSnapshotMessage snapshot:
                    return Compacted(snapshot);
                case CompactRobotSnapshotMessage compact:
                    return Delta(compact.Tick, compact.Robots);
                case ShotClaimMessage shot:
                    return new ShotClaimMessage
                    {
                        ShotSeq = (uint)Interlocked.Increment(ref _shotSeq), Weapon = shot.Weapon, Origin = shot.Origin, Direction = shot.Direction,
                        RobotId = shot.RobotId, WeakPoint = shot.WeakPoint, Distance = shot.Distance,
                    };
                default:
                    return message;
            }
        }

        /// <summary>Forme compacte : le siège visé donné, sinon celui de <see cref="SeatOfUser"/>.</summary>
        private CompactRobotSnapshotMessage Compacted(RobotSnapshotMessage snapshot)
        {
            var robots = new List<CompactRobotPoseData>(snapshot.Robots.Count);
            foreach (RobotPoseData r in snapshot.Robots)
            {
                uint seat = r.TargetSeat != 0 || string.IsNullOrEmpty(r.TargetUserId) ? r.TargetSeat : SeatOfUser?.Invoke(r.TargetUserId) ?? 0;
                robots.Add(Compact.FromPose(r, seat));
            }

            return Delta(snapshot.Tick, robots);
        }

        private CompactRobotSnapshotMessage Delta(uint tick, IReadOnlyList<CompactRobotPoseData> robots)
        {
            double now = _clock.ElapsedSeconds;
            bool full = Interlocked.Exchange(ref _fullRobotsDue, 0) == 1 || now - _lastFullRobots >= FullRobotsPeriodSeconds - 1e-6;
            var changed = new List<CompactRobotPoseData>(robots.Count);
            if (full)
            {
                _sentRobots.Clear();
                _lastFullRobots = now;
            }

            foreach (CompactRobotPoseData robot in robots)
            {
                var key = new RobotKey(robot);
                if (full || !_sentRobots.TryGetValue(robot.RobotId, out RobotKey sent) || !sent.Equals(key))
                {
                    changed.Add(robot);
                    _sentRobots[robot.RobotId] = key;
                }
            }

            return new CompactRobotSnapshotMessage { Tick = tick, Robots = changed, Full = full };
        }

        /// <summary>Un robot tel qu'il part sur le fil : deux poses de même clé sont identiques pour les autres.</summary>
        private readonly struct RobotKey : IEquatable<RobotKey>
        {
            private readonly int _x;
            private readonly int _y;
            private readonly int _z;
            private readonly int _yaw;
            private readonly RobotState _state;
            private readonly uint _seat;
            private readonly uint _aim;

            public RobotKey(CompactRobotPoseData pose)
            {
                _x = pose.XCm;
                _y = pose.YCm;
                _z = pose.ZCm;
                _yaw = pose.YawCdeg;
                _state = pose.State;
                _seat = pose.TargetSeat;
                _aim = pose.AimProgress;
            }

            public bool Equals(RobotKey other) =>
                _x == other._x && _y == other._y && _z == other._z && _yaw == other._yaw && _state == other._state && _seat == other._seat && _aim == other._aim;

            public override bool Equals(object obj) => obj is RobotKey other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(_x, _y, _z, _yaw, _state, _seat, _aim);
        }
    }
}
