using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Ce que l'ADR 0010 change aux messages reçus, avant la file de <see cref="MatchTransport.TryReceive"/> :
    /// <list type="bullet">
    /// <item><c>ServerFrame</c> est remise en poses absolues : chaque <c>RobotDelta</c> et chaque
    /// <c>PlayerDelta</c> s'applique à la dernière pose reçue de ce robot ou de ce siège sur la
    /// connexion ; les bases sont remises à zéro à chaque connexion (entrée et reprise), une trame
    /// complète remplace celles des robots. Une variation sans base est comptée
    /// (<see cref="UnresolvedDeltas"/>) et jetée. Les poses compactes des coéquipiers reçoivent aussi
    /// leur <c>Position</c> et leur <c>Rotation</c>, et les identifiants vides des événements sont
    /// remplis depuis les sièges.</item>
    /// <item><c>SquadRoster</c> (code 19) donne les sièges et l'hôte ; <c>HostMigration.new_host_seat</c>
    /// désigne le nouvel hôte quand <c>new_host_user_id</c> est vide. Son drapeau <c>connected</c>
    /// est exposé siège par siège (<see cref="IsSeatConnected"/>, <see cref="SeatConnectionChanged"/>,
    /// ADR 0014) : un siège gardé 30 s pour un joueur coupé reste au roster, non connecté. Son
    /// <c>display_name</c> l'est aussi (<see cref="DisplayNameOfSeat"/>, <see cref="SeatDisplayNameChanged"/>,
    /// ADR 0015).</item>
    /// </list>
    /// Tout se passe sur le thread de réception du socket, un message à la fois.
    /// </summary>
    public sealed partial class MatchTransport
    {
        private readonly object _incoming = new object();
        private readonly Dictionary<uint, CompactRobotPoseData> _robotBases = new Dictionary<uint, CompactRobotPoseData>();
        private readonly Dictionary<uint, PlayerStateMessage> _seatBases = new Dictionary<uint, PlayerStateMessage>();
        private readonly Dictionary<uint, string> _users = new Dictionary<uint, string>();
        private readonly Dictionary<uint, bool> _connected = new Dictionary<uint, bool>();
        private readonly Dictionary<uint, string> _names = new Dictionary<uint, string>();
        private readonly ConcurrentQueue<(uint Seat, bool Connected)> _seatChanges = new ConcurrentQueue<(uint, bool)>();
        private readonly ConcurrentQueue<(uint Seat, string Name)> _nameChanges = new ConcurrentQueue<(uint, string)>();
        private int _unresolved;

        /// <summary>Variations reçues sans pose de base sur la connexion, jetées.</summary>
        public int UnresolvedDeltas => Volatile.Read(ref _unresolved);

        /// <summary>Un siège est devenu connecté (vrai) ou ne l'est plus (faux), d'après deux <c>SquadRoster</c>
        /// successifs ; un siège qui quitte le roster compte comme déconnecté. Levé par <see cref="Update"/>,
        /// sur le thread de la simulation, jamais sur celui du socket.</summary>
        public event Action<uint, bool> SeatConnectionChanged;

        /// <summary>Le pseudonyme d'un siège a changé d'un <c>SquadRoster</c> au suivant (ADR 0015) : nouveau
        /// pseudonyme, vide si le siège n'en a plus ou quitte le roster. Levé par <see cref="Update"/>, après
        /// <see cref="SeatConnectionChanged"/>, sur le thread de la simulation.</summary>
        public event Action<uint, string> SeatDisplayNameChanged;

        /// <summary>Pseudonyme du joueur d'un siège d'après le dernier <c>SquadRoster</c> (ADR 0015), vide s'il
        /// n'en a pas ou si le siège est inconnu.</summary>
        public string DisplayNameOfSeat(uint seat)
        {
            lock (_incoming)
            {
                return _names.TryGetValue(seat, out string name) ? name : string.Empty;
            }
        }

        /// <summary>Vrai si le dernier <c>SquadRoster</c> dit ce siège occupé par un joueur connecté.</summary>
        public bool IsSeatConnected(uint seat)
        {
            lock (_incoming)
            {
                return _connected.TryGetValue(seat, out bool connected) && connected;
            }
        }

        /// <summary>Siège du joueur local d'après le dernier <c>SquadRoster</c>, 0 sans siège connu.</summary>
        public uint LocalSeat => SeatOf(LocalUserId);

        /// <summary>Joueur d'un siège d'après le dernier <c>SquadRoster</c>, vide si inconnu.</summary>
        public string UserOfSeat(uint seat)
        {
            lock (_incoming)
            {
                return _users.TryGetValue(seat, out string user) ? user : string.Empty;
            }
        }

        /// <summary>Siège d'un joueur d'après le dernier <c>SquadRoster</c>, 0 si inconnu.</summary>
        public uint SeatOf(string userId)
        {
            lock (_incoming)
            {
                return string.IsNullOrEmpty(userId) ? 0 : _users.FirstOrDefault(e => e.Value == userId).Key;
            }
        }

        /// <summary>Nouvelle connexion au socket : le serveur repart d'envois complets (ADR 0010, point 6).</summary>
        private void ResetIncoming()
        {
            lock (_incoming)
            {
                _robotBases.Clear();
                _seatBases.Clear();
            }
        }

        /// <summary>Nouveau match : aucun siège connu jusqu'à son premier <c>SquadRoster</c>.</summary>
        private void ClearSeats()
        {
            lock (_incoming)
            {
                _users.Clear();
                _connected.Clear();
                _names.Clear();
                while (_seatChanges.TryDequeue(out _))
                {
                }

                while (_nameChanges.TryDequeue(out _))
                {
                }
            }
        }

        /// <summary>Sur le thread de la simulation (<see cref="Update"/>).</summary>
        private void RaiseSeatChanges()
        {
            while (_seatChanges.TryDequeue(out (uint Seat, bool Connected) change))
            {
                SeatConnectionChanged?.Invoke(change.Seat, change.Connected);
            }

            while (_nameChanges.TryDequeue(out (uint Seat, string Name) change))
            {
                SeatDisplayNameChanged?.Invoke(change.Seat, change.Name);
            }
        }

        /// <summary>Sous <c>_incoming</c> : remplace les sièges et met en file chaque drapeau changé.</summary>
        private void SetSeats(SquadRosterMessage roster)
        {
            var before = new Dictionary<uint, bool>(_connected);
            var namesBefore = new Dictionary<uint, string>(_names);
            _users.Clear();
            _connected.Clear();
            _names.Clear();
            foreach (SeatAssignmentData seat in roster.Seats)
            {
                _users[seat.Seat] = seat.UserId;
                _connected[seat.Seat] = seat.Connected;
                _names[seat.Seat] = seat.DisplayName ?? string.Empty;
            }

            foreach (uint seat in before.Keys.Union(_connected.Keys).OrderBy(n => n))
            {
                bool was = before.TryGetValue(seat, out bool b) && b;
                bool now = _connected.TryGetValue(seat, out bool c) && c;
                if (was != now)
                {
                    _seatChanges.Enqueue((seat, now));
                }
            }

            foreach (uint seat in namesBefore.Keys.Union(_names.Keys).OrderBy(n => n))
            {
                string was = namesBefore.TryGetValue(seat, out string b) ? b : string.Empty;
                string now = _names.TryGetValue(seat, out string c) ? c : string.Empty;
                if (was != now)
                {
                    _nameChanges.Enqueue((seat, now));
                }
            }
        }

        private IMatchMessage Incoming(IMatchMessage message)
        {
            switch (message)
            {
                case ServerFrameMessage frame:
                    lock (_incoming)
                    {
                        return Resolve(frame);
                    }

                case SquadRosterMessage roster:
                    string host;
                    lock (_incoming)
                    {
                        SetSeats(roster);
                        host = _users.TryGetValue(roster.HostSeat, out string id) ? id : string.Empty;
                    }

                    SetHost(host); // hôte absent du roster : inconnu, plutôt qu'un hôte périmé

                    return roster;
                case HostMigrationMessage migration:
                    if (migration.NewHostUserId.Length == 0)
                    {
                        migration.NewHostUserId = UserOfSeat(migration.NewHostSeat);
                    }

                    SetHost(migration.NewHostUserId);
                    return migration;
                case PickupGrantedMessage pickup when pickup.UserId.Length == 0:
                    pickup.UserId = UserOfSeat(pickup.Seat);
                    return pickup;
                default:
                    return message;
            }
        }

        private ServerFrameMessage Resolve(ServerFrameMessage frame)
        {
            var players = new List<PlayerStateMessage>(frame.Players.Count + frame.PlayerDeltas.Count);
            foreach (PlayerStateMessage player in frame.Players)
            {
                PlayerStateMessage absolute = WithFloats(player);
                _seatBases[player.Seat] = absolute;
                players.Add(absolute);
            }

            foreach (PlayerDeltaData d in frame.PlayerDeltas)
            {
                if (!_seatBases.TryGetValue(d.Seat, out PlayerStateMessage from) || from.PositionCm == null)
                {
                    Interlocked.Increment(ref _unresolved);
                    continue;
                }

                PlayerStateMessage next = WithFloats(new PlayerStateMessage
                {
                    Seat = d.Seat, Tick = unchecked(from.Tick + d.Dtick),
                    PositionCm = new CompactVec3Data { XCm = unchecked(from.PositionCm.XCm + d.DxCm), YCm = unchecked(from.PositionCm.YCm + d.DyCm), ZCm = unchecked(from.PositionCm.ZCm + d.DzCm) },
                    YawCdeg = unchecked(from.YawCdeg + d.DyawCdeg), PitchCdeg = unchecked(from.PitchCdeg + d.DpitchCdeg),
                    Weapon = d.Weapon ?? from.Weapon, Status = d.Status ?? from.Status, InCover = d.InCover ?? from.InCover,
                });
                _seatBases[d.Seat] = next;
                players.Add(next);
            }

            frame.Players = players;
            frame.PlayerDeltas = System.Array.Empty<PlayerDeltaData>();
            frame.Robots = Resolve(frame.Robots);
            FillUsers(frame);
            return frame;
        }

        private CompactRobotSnapshotMessage Resolve(CompactRobotSnapshotMessage robots)
        {
            if (robots == null)
            {
                return null;
            }

            if (robots.Full)
            {
                _robotBases.Clear();
            }

            var absolute = new List<CompactRobotPoseData>(robots.Robots.Count + robots.Deltas.Count);
            foreach (CompactRobotPoseData robot in robots.Robots)
            {
                _robotBases[robot.RobotId] = robot;
                absolute.Add(robot);
            }

            foreach (RobotDeltaData d in robots.Deltas)
            {
                if (!_robotBases.TryGetValue(d.RobotId, out CompactRobotPoseData from))
                {
                    Interlocked.Increment(ref _unresolved);
                    continue;
                }

                CompactRobotPoseData next = Compact.Apply(from, d);
                _robotBases[d.RobotId] = next;
                absolute.Add(next);
            }

            robots.Robots = absolute;
            robots.Deltas = System.Array.Empty<RobotDeltaData>();
            return robots;
        }

        /// <summary>Pose compacte : <c>Position</c> et <c>Rotation</c> en unités du jeu, pour l'interpolation.</summary>
        private static PlayerStateMessage WithFloats(PlayerStateMessage p)
        {
            if (p.PositionCm != null)
            {
                p.Position = Compact.ToMeters(p.PositionCm);
                p.Rotation = Compact.Rotation(p.YawCdeg, p.PitchCdeg);
            }

            return p;
        }

        private void FillUsers(ServerFrameMessage frame)
        {
            string User(string current, uint seat) => current.Length > 0 || seat == 0 || !_users.TryGetValue(seat, out string id) ? current : id;
            foreach (RobotFireIntentMessage m in frame.FireIntents)
            {
                m.TargetUserId = User(m.TargetUserId, m.TargetSeat);
            }

            foreach (RobotDamagedMessage m in frame.RobotsDamaged)
            {
                m.ByUserId = User(m.ByUserId, m.BySeat);
            }

            foreach (KillConfirmedMessage m in frame.Kills)
            {
                m.ByUserId = User(m.ByUserId, m.BySeat);
                if (m.AssistUserIds.Count == 0 && m.AssistSeats.Count > 0)
                {
                    // Un siège inconnu du roster n'a pas d'identifiant : omis, plutôt qu'une chaîne vide.
                    m.AssistUserIds = m.AssistSeats.Select(seat => User(string.Empty, seat)).Where(id => id.Length > 0).ToArray();
                }
            }

            foreach (ScoreUpdateMessage m in frame.Scores)
            {
                m.UserId = User(m.UserId, m.Seat);
            }

            foreach (DownedStateMessage m in frame.Downed)
            {
                m.UserId = User(m.UserId, m.Seat);
                m.ReviverUserId = User(m.ReviverUserId, m.ReviverSeat);
            }
        }
    }
}
