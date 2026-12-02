using System;
using System.Collections.Generic;
using System.Numerics;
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
        public RobotView(CompactRobotPose data, Vector3 position, float yaw, bool extrapolated)
        {
            Data = data;
            Position = position;
            Yaw = yaw;
            Extrapolated = extrapolated;
        }

        /// <summary>Identifiant, état, siège visé et visée du dernier instantané rendu.</summary>
        public CompactRobotPose Data { get; }

        public Vector3 Position { get; }

        public float Yaw { get; }

        public bool Extrapolated { get; }
    }

    /// <summary>
    /// Robots simulés par l'hôte, lus dans <c>ServerFrame.robots</c> (ADR 0008) et rendus avec
    /// <see cref="Interpolation.DelaySeconds"/> de retard sur l'horloge de l'hôte estimée par
    /// <see cref="RemoteClock"/>. Une trame partielle ne porte que les robots changés : les
    /// autres gardent leur pose à cette date. Une trame complète retire les robots absents.
    /// Un seul thread.
    /// </summary>
    public sealed class RobotInterpolator
    {
        private readonly Dictionary<uint, PoseTrack<CompactRobotPose>> _tracks = new Dictionary<uint, PoseTrack<CompactRobotPose>>();
        private readonly HashSet<uint> _seen = new HashSet<uint>();
        private readonly List<uint> _gone = new List<uint>();
        private double _latest = double.NegativeInfinity;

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
            if (time < _latest - RemoteClock.SnapSeconds)
            {
                _tracks.Clear(); // horloge de l'hôte repartie (nouvel hôte) : sa RemoteClock repart d'elle-même
            }

            _latest = Math.Max(_latest, time);
            Clock.AddSample(time, localSeconds);
            _seen.Clear();
            foreach (CompactRobotPose robot in snapshot.Robots)
            {
                if (!_tracks.TryGetValue(robot.RobotId, out PoseTrack<CompactRobotPose> track))
                {
                    _tracks[robot.RobotId] = track = new PoseTrack<CompactRobotPose>();
                }

                track.Add(time, robot.Position, Interpolation.FromYaw(robot.Yaw), robot);
                _seen.Add(robot.RobotId);
            }

            _gone.Clear();
            foreach (KeyValuePair<uint, PoseTrack<CompactRobotPose>> entry in _tracks)
            {
                if (_seen.Contains(entry.Key))
                {
                    continue;
                }

                if (snapshot.Full)
                {
                    _gone.Add(entry.Key);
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

        /// <summary>Oublie tout : nouvel hôte, nouvelle horloge (migration d'hôte).</summary>
        public void Reset()
        {
            _tracks.Clear();
            _latest = double.NegativeInfinity;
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
            double time = Clock.ToRemote(localSeconds) - Interpolation.DelaySeconds;
            foreach (PoseTrack<CompactRobotPose> track in _tracks.Values)
            {
                if (track.TrySample(time, out TrackPose<CompactRobotPose> pose))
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
        public TeammateView(SeatedPlayerState state, Vector3 position, Quaternion rotation, bool extrapolated)
        {
            State = state;
            Position = position;
            Rotation = rotation;
            Extrapolated = extrapolated;
        }

        /// <summary>Siège, arme, état et couverture du dernier <c>PlayerState</c> rendu.</summary>
        public SeatedPlayerState State { get; }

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
        private readonly Dictionary<uint, (RemoteClock Clock, PoseTrack<SeatedPlayerState> Track)> _seats =
            new Dictionary<uint, (RemoteClock, PoseTrack<SeatedPlayerState>)>();

        public IEnumerable<uint> Seats => _seats.Keys;

        public void Add(SeatedPlayerState player, double localSeconds)
        {
            if (player?.State == null || player.Seat == 0)
            {
                return;
            }

            double time = (double)player.State.Tick / Interpolation.TicksPerSecond;
            if (!_seats.TryGetValue(player.Seat, out var seat) || time < seat.Track.LatestTime - RemoteClock.SnapSeconds)
            {
                // Nouveau siège, ou simulation de ce joueur redémarrée : piste neuve (sa RemoteClock repart d'elle-même).
                _seats[player.Seat] = seat = (seat.Clock ?? new RemoteClock(), new PoseTrack<SeatedPlayerState>());
            }

            if (seat.Track.Add(time, player.State.Position, player.State.Rotation, player))
            {
                seat.Clock.AddSample(time, localSeconds);
            }
        }

        public bool TrySample(uint seat, double localSeconds, out TeammateView view)
        {
            view = default;
            if (!_seats.TryGetValue(seat, out var entry))
            {
                return false;
            }

            double time = entry.Clock.ToRemote(localSeconds) - Interpolation.DelaySeconds;
            if (!entry.Track.TrySample(time, out TrackPose<SeatedPlayerState> pose))
            {
                return false;
            }

            view = new TeammateView(pose.Payload, pose.Position, pose.Rotation, pose.Extrapolated);
            return true;
        }

        /// <summary>Le joueur de ce siège a quitté le match.</summary>
        public bool Remove(uint seat) => _seats.Remove(seat);

        public void Clear() => _seats.Clear();
    }
}
