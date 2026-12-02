using System;
using System.Collections.Generic;
using System.Threading;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Formes envoyées (ADR 0008 et 0010), sans que la simulation ait à les connaître :
    /// <list type="bullet">
    /// <item>la pose part en forme compacte (<c>position_cm</c>, <c>yaw_cdeg</c>, <c>pitch_cdeg</c>),
    /// <c>position</c> et <c>rotation</c> vides, roulis perdu, sans siège (le serveur le remplit) ;</item>
    /// <item>les robots de l'hôte partent tous, en poses absolues, toutes les 5 s, à chaque connexion
    /// (entrée et reprise) et quand le joueur local devient l'hôte ; entre-temps, un robot changé part
    /// en variation (<c>RobotDelta</c>) depuis sa dernière pose envoyée sur cette connexion, un robot
    /// encore jamais envoyé en pose absolue, un robot inchangé pas du tout. Les variations se calculent
    /// sur les entiers déjà arrondis (le lacet aussi, sans repli à ±180°) : elles ne dérivent pas ;</item>
    /// <item><c>ShotClaim.shot_seq</c> est renuméroté à partir de 1 à chaque connexion au socket.</item>
    /// </list>
    /// </summary>
    public sealed partial class MatchTransport
    {
        /// <summary>Période des envois complets de robots (ADR 0010, point 6).</summary>
        public const double FullRobotsPeriodSeconds = 5.0;

        private readonly Dictionary<uint, CompactRobotPoseData> _sentRobots = new Dictionary<uint, CompactRobotPoseData>();
        private double _lastFullRobots = double.NegativeInfinity;
        private int _fullRobotsDue = 1;
        private int _shotSeq;

        /// <summary>
        /// Siège d'un joueur, pour traduire <c>RobotPoseData.TargetUserId</c> en <c>target_seat</c>
        /// quand la simulation n'a pas rempli <c>TargetSeat</c>. Sans fonction, le dernier
        /// <c>SquadRoster</c> (<see cref="SeatOf"/>) ; pour un joueur inconnu, la cible part à 0.
        /// </summary>
        public Func<string, uint> SeatOfUser { get; set; }

        private void NewConnection()
        {
            Interlocked.Exchange(ref _shotSeq, 0);
            ForceFullRobots();
            ResetIncoming();
            ReleaseHeld(0, true); // rien de l'ancienne connexion ne reste retenu
        }

        private void ForceFullRobots() => Interlocked.Exchange(ref _fullRobotsDue, 1);

        /// <summary>Forme envoyée d'un événement de la simulation.</summary>
        private IMatchMessage Outgoing(IMatchMessage message)
        {
            if (message is ShotClaimMessage shot)
            {
                return new ShotClaimMessage
                {
                    ShotSeq = (uint)Interlocked.Increment(ref _shotSeq), Weapon = shot.Weapon, Origin = shot.Origin, Direction = shot.Direction,
                    RobotId = shot.RobotId, WeakPoint = shot.WeakPoint, Distance = shot.Distance,
                };
            }

            return message;
        }

        private ClientFrameMessage Frame(PlayerStateMessage state, IMatchMessage robots) => new ClientFrameMessage
        {
            State = state == null ? null : CompactPose(state),
            Robots = robots switch
            {
                RobotSnapshotMessage snapshot => Compacted(snapshot),
                CompactRobotSnapshotMessage compact => Delta(compact.Tick, compact.Robots),
                _ => null,
            },
        };

        private static PlayerStateMessage CompactPose(PlayerStateMessage state)
        {
            (int yaw, int pitch) = state.PositionCm != null ? (state.YawCdeg, state.PitchCdeg) : Compact.YawPitch(state.Rotation);
            return new PlayerStateMessage
            {
                Tick = state.Tick, Weapon = state.Weapon, Status = state.Status, InCover = state.InCover,
                PositionCm = state.PositionCm ?? Compact.ToCompact(state.Position), YawCdeg = yaw, PitchCdeg = pitch,
            };
        }

        /// <summary>Forme compacte : le siège visé donné, sinon celui de <see cref="SeatOfUser"/>.</summary>
        private CompactRobotSnapshotMessage Compacted(RobotSnapshotMessage snapshot)
        {
            var robots = new List<CompactRobotPoseData>(snapshot.Robots.Count);
            foreach (RobotPoseData r in snapshot.Robots)
            {
                uint seat = r.TargetSeat != 0 || string.IsNullOrEmpty(r.TargetUserId) ? r.TargetSeat
                    : SeatOfUser != null ? SeatOfUser(r.TargetUserId) : SeatOf(r.TargetUserId);
                robots.Add(Compact.FromPose(r, seat));
            }

            return Delta(snapshot.Tick, robots);
        }

        private CompactRobotSnapshotMessage Delta(uint tick, IReadOnlyList<CompactRobotPoseData> robots)
        {
            double now = _clock.ElapsedSeconds;
            bool full = Interlocked.Exchange(ref _fullRobotsDue, 0) == 1 || now - _lastFullRobots >= FullRobotsPeriodSeconds - 1e-6;
            var absolute = new List<CompactRobotPoseData>(full ? robots.Count : 0);
            var deltas = new List<RobotDeltaData>();
            if (full)
            {
                _sentRobots.Clear();
                _lastFullRobots = now;
            }

            foreach (CompactRobotPoseData robot in robots)
            {
                CompactRobotPoseData copy = Compact.Copy(robot);
                if (full || !_sentRobots.TryGetValue(robot.RobotId, out CompactRobotPoseData sent))
                {
                    absolute.Add(copy);
                }
                else if (Compact.Between(sent, copy) is RobotDeltaData delta)
                {
                    deltas.Add(delta);
                }

                _sentRobots[robot.RobotId] = copy;
            }

            return new CompactRobotSnapshotMessage { Tick = tick, Robots = absolute, Deltas = deltas, Full = full };
        }
    }
}
