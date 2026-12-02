using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;

namespace Game.Net.Match
{
    /// <summary>Réglages communs de l'interpolation des entités distantes.</summary>
    public static class Interpolation
    {
        /// <summary>Retard de rendu des entités distantes (section 5, « Budget réseau »). La spec
        /// le fixe ; balance/ ne le porte pas.</summary>
        public const double DelaySeconds = 0.15;

        /// <summary>Hypothèse : <c>tick</c> de <c>PlayerState</c> et <c>CompactRobotSnapshot</c> compte
        /// les pas de simulation de l'émetteur, à 30 Hz. Le contrat ne dit pas l'unité (voir client/README.md).</summary>
        public const int TicksPerSecond = GameSimulation.StepsPerSecond;

        /// <summary>Rotation autour de Y d'un lacet en radians (même convention que <c>RobotPoseData.Yaw</c>).</summary>
        public static Quaternion FromYaw(float yaw) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        /// <summary>Lacet d'une rotation autour de Y, dans ]−π, π].</summary>
        public static float ToYaw(Quaternion rotation)
        {
            double yaw = 2 * Math.Atan2(rotation.Y, rotation.W);
            if (yaw > Math.PI)
            {
                yaw -= 2 * Math.PI;
            }
            else if (yaw <= -Math.PI)
            {
                yaw += 2 * Math.PI;
            }

            return (float)yaw;
        }
    }

    /// <summary>Un robot tel qu'il faut l'afficher maintenant, dans le repère de l'escouade.</summary>
    public readonly struct RobotView
    {
        public RobotView(CompactRobotPoseData data, Vector3 position, float yaw, bool extrapolated)
        {
            Data = data;
            Position = position;
            Yaw = yaw;
            Extrapolated = extrapolated;
        }

        /// <summary>Identifiant, état, siège visé et visée du dernier instantané rendu.</summary>
        public CompactRobotPoseData Data { get; }

        public Vector3 Position { get; }

        public float Yaw { get; }

        public bool Extrapolated { get; }
    }

    /// <summary>
    /// Robots simulés par l'hôte, lus dans <c>ServerFrame.robots</c> (ADR 0008) et rendus avec
    /// <see cref="Interpolation.DelaySeconds"/> de retard sur l'horloge de l'hôte estimée par
    /// <see cref="RemoteClock"/>. Une trame partielle ne porte que les robots changés : les
    /// autres gardent leur pose à cette date. Une trame complète retire les robots absents.
    /// Quand l'horloge de l'hôte change de base (<see cref="RemoteClock.Epoch"/> : saccade de
    /// l'hôte, nouvel hôte), chaque piste repart de sa dernière pose. Un seul thread.
    /// </summary>
    public sealed class RobotInterpolator
    {
        private readonly Dictionary<uint, PoseTrack<CompactRobotPoseData>> _tracks = new Dictionary<uint, PoseTrack<CompactRobotPoseData>>();
        private readonly HashSet<uint> _seen = new HashSet<uint>();
        private readonly List<uint> _gone = new List<uint>();
        private int _epoch;

        public RemoteClock Clock { get; } = new RemoteClock();

        public int Count => _tracks.Count;

        /// <summary>Ajoute les robots d'une trame reçue à la date locale <paramref name="localSeconds"/>.</summary>
        public void Add(CompactRobotSnapshotMessage snapshot, double localSeconds)
        {
            if (snapshot == null)
            {
                return;
            }

            double time = (double)snapshot.Tick / Interpolation.TicksPerSecond;
            Clock.AddSample(time, localSeconds);
            bool newBase = Clock.Epoch != _epoch;
            _epoch = Clock.Epoch;
            _seen.Clear();
            foreach (CompactRobotPoseData robot in snapshot.Robots)
            {
                if (newBase || !_tracks.TryGetValue(robot.RobotId, out PoseTrack<CompactRobotPoseData> track))
                {
                    _tracks[robot.RobotId] = track = new PoseTrack<CompactRobotPoseData>();
                }

                track.Add(time, Compact.Position(robot), Interpolation.FromYaw(Compact.FromCentidegrees(robot.YawCdeg)), robot);
                _seen.Add(robot.RobotId);
            }

            _gone.Clear();
            foreach (KeyValuePair<uint, PoseTrack<CompactRobotPoseData>> entry in _tracks)
            {
                if (_seen.Contains(entry.Key))
                {
                    continue;
                }

                if (snapshot.Full)
                {
                    _gone.Add(entry.Key);
                }
                else if (newBase)
                {
                    entry.Value.Restart(time);
                }
                else
                {
                    entry.Value.Hold(time); // inchangé depuis la trame précédente
                }
            }

            foreach (uint id in _gone)
            {
                _tracks.Remove(id);
            }
        }

        /// <summary>
        /// Migration d'hôte (<c>HostMigration</c>) : l'horloge du nouvel hôte n'a rien à voir avec
        /// celle de l'ancien. Chaque robot reste à la pose rendue à <paramref name="localSeconds"/>
        /// jusqu'à la première trame du nouvel hôte, puis repart de là.
        /// </summary>
        public void HostChanged(double localSeconds)
        {
            if (Clock.HasEstimate)
            {
                double time = Clock.ToRemote(localSeconds) - Interpolation.DelaySeconds;
                foreach (PoseTrack<CompactRobotPoseData> track in _tracks.Values)
                {
                    if (track.TrySample(time, out TrackPose<CompactRobotPoseData> pose))
                    {
                        track.Restart(time, pose);
                    }
                }
            }

            Clock.Reset();
        }

        /// <summary>Oublie tout, robots compris (fin du match).</summary>
        public void Reset()
        {
            _tracks.Clear();
            Clock.Reset();
        }

        /// <summary>Remplit <paramref name="results"/> des robots à afficher à la date locale, par identifiant croissant ; rend leur nombre.</summary>
        public int Sample(double localSeconds, List<RobotView> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            // Sans horloge (juste après HostChanged) : la dernière pose de chaque robot.
            double time = Clock.HasEstimate ? Clock.ToRemote(localSeconds) - Interpolation.DelaySeconds : double.PositiveInfinity;
            foreach (PoseTrack<CompactRobotPoseData> track in _tracks.Values)
            {
                if (track.TrySample(time, out TrackPose<CompactRobotPoseData> pose))
                {
                    results.Add(new RobotView(pose.Payload, pose.Position, Interpolation.ToYaw(pose.Rotation), pose.Extrapolated));
                }
            }

            results.Sort((a, b) => a.Data.RobotId.CompareTo(b.Data.RobotId));
            return results.Count;
        }
    }

    /// <summary>Un coéquipier tel qu'il faut l'afficher maintenant, dans le repère de l'escouade.</summary>
    public readonly struct TeammateView
    {
        public TeammateView(PlayerStateMessage state, Vector3 position, Quaternion rotation, bool extrapolated)
        {
            State = state;
            Position = position;
            Rotation = rotation;
            Extrapolated = extrapolated;
        }

        /// <summary>Siège, arme, état et couverture du dernier <c>PlayerState</c> rendu.</summary>
        public PlayerStateMessage State { get; }

        public Vector3 Position { get; }

        public Quaternion Rotation { get; }

        public bool Extrapolated { get; }
    }

    /// <summary>
    /// Poses des coéquipiers lues dans <c>ServerFrame.players</c>, rangées par siège, chacune sur
    /// l'horloge de son téléphone (une <see cref="RemoteClock"/> par siège), rendues avec
    /// <see cref="Interpolation.DelaySeconds"/> de retard. Un <c>PlayerState</c> répété d'une trame
    /// à l'autre (pas de nouvel état reçu par le serveur) est ignoré. Un seul thread.
    /// </summary>
    public sealed class TeammateInterpolator
    {
        private readonly Dictionary<uint, Seat> _seats = new Dictionary<uint, Seat>();

        public IEnumerable<uint> Seats => _seats.Keys;

        public void Add(PlayerStateMessage player, double localSeconds)
        {
            if (player == null || player.Seat == 0)
            {
                return;
            }

            double time = (double)player.Tick / Interpolation.TicksPerSecond;
            if (!_seats.TryGetValue(player.Seat, out Seat seat))
            {
                _seats[player.Seat] = seat = new Seat();
            }

            // Chaque nouvel état nourrit l'horloge, même refusé par la piste : c'est ainsi qu'elle voit
            // l'émetteur prendre du retard (saccade) et change de base. Un état répété ne la nourrit pas.
            if (time > seat.Fed || time < seat.Fed - RemoteClock.SnapSeconds)
            {
                seat.Clock.AddSample(time, localSeconds);
                seat.Fed = time;
            }

            if (seat.Epoch != seat.Clock.Epoch)
            {
                // Nouvelle base (saccade de l'émetteur, simulation redémarrée) : piste neuve.
                seat.Track = new PoseTrack<PlayerStateMessage>();
                seat.Epoch = seat.Clock.Epoch;
            }

            seat.Track.Add(time, player.Position, player.Rotation, player);
        }

        public bool TrySample(uint seat, double localSeconds, out TeammateView view)
        {
            view = default;
            if (!_seats.TryGetValue(seat, out Seat entry) || !entry.Clock.HasEstimate)
            {
                return false;
            }

            double time = entry.Clock.ToRemote(localSeconds) - Interpolation.DelaySeconds;
            if (!entry.Track.TrySample(time, out TrackPose<PlayerStateMessage> pose))
            {
                return false;
            }

            view = new TeammateView(pose.Payload, pose.Position, pose.Rotation, pose.Extrapolated);
            return true;
        }

        /// <summary>Le joueur de ce siège a quitté le match.</summary>
        public bool Remove(uint seat) => _seats.Remove(seat);

        public void Clear() => _seats.Clear();

        private sealed class Seat
        {
            public RemoteClock Clock { get; } = new RemoteClock();

            public PoseTrack<PlayerStateMessage> Track { get; set; } = new PoseTrack<PlayerStateMessage>();

            public int Epoch { get; set; }

            /// <summary>Date du dernier état qui a nourri l'horloge.</summary>
            public double Fed { get; set; } = double.NegativeInfinity;
        }
    }
}
