using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.Net.Match
{
    /// <summary>Pose rendue par une piste, avec la charge de l'instantané qui la porte.</summary>
    public readonly struct TrackPose<TPayload>
    {
        public TrackPose(Vector3 position, Quaternion rotation, TPayload payload, bool extrapolated)
        {
            Position = position;
            Rotation = rotation;
            Payload = payload;
            Extrapolated = extrapolated;
        }

        public Vector3 Position { get; }

        public Quaternion Rotation { get; }

        /// <summary>Données discrètes (état, cible, arme) du dernier instantané antérieur à la date rendue.</summary>
        public TPayload Payload { get; }

        /// <summary>Vrai quand la date rendue dépasse le dernier instantané : pose prolongée ou gelée.</summary>
        public bool Extrapolated { get; }
    }

    /// <summary>
    /// Instantanés datés d'une entité (un robot, un coéquipier), rendus à une date donnée :
    /// interpolation linéaire de la position, sphérique de la rotation (chemin le plus court),
    /// prolongation à vitesse (linéaire et angulaire) constante pendant <see cref="MaxExtrapolationSeconds"/> au plus
    /// puis gel quand les instantanés manquent. Un instantané en double, ou plus ancien que la
    /// dernière date rendue, est ignoré : la pose rendue ne revient jamais en arrière quand les
    /// paquets arrivent dans le désordre.
    /// </summary>
    public sealed class PoseTrack<TPayload>
    {
        /// <summary>Prolongation maximale sans nouvel instantané : deux paquets perdus à 10 Hz.
        /// Valeur de ce client, ni dans la spec ni dans balance/.</summary>
        public const double MaxExtrapolationSeconds = 0.2;

        private const int Capacity = 32;

        private readonly List<Sample> _samples = new List<Sample>(Capacity);
        private double _rendered = double.NegativeInfinity;

        /// <summary>Date du plus récent instantané, <see cref="double.NegativeInfinity"/> sans instantané.</summary>
        public double LatestTime => _samples.Count == 0 ? double.NegativeInfinity : _samples[_samples.Count - 1].Time;

        public int Count => _samples.Count;

        /// <summary>Ajoute un instantané daté. Faux s'il est en double, périmé ou non fini.</summary>
        public bool Add(double time, Vector3 position, Quaternion rotation, TPayload payload)
        {
            if (double.IsNaN(time) || double.IsInfinity(time) || time <= _rendered)
            {
                return false;
            }

            int index = _samples.BinarySearch(new Sample(time), Sample.ByTime);
            if (index >= 0)
            {
                return false;
            }

            _samples.Insert(~index, new Sample(time, position, rotation == default ? Quaternion.Identity : Quaternion.Normalize(rotation), payload));
            if (_samples.Count > Capacity)
            {
                _samples.RemoveAt(0);
            }

            return true;
        }

        /// <summary>Reprend le dernier instantané à la date <paramref name="time"/> : l'entité n'a pas
        /// bougé (trame partielle de l'ADR 0008). Faux sans instantané ou si la date n'est pas plus récente.</summary>
        public bool Hold(double time)
        {
            if (_samples.Count == 0 || time <= LatestTime)
            {
                return false;
            }

            Sample last = _samples[_samples.Count - 1];
            return Add(time, last.Position, last.Rotation, last.Payload);
        }

        /// <summary>Repart de zéro avec le dernier instantané seul, redaté <paramref name="time"/> :
        /// l'horloge de l'émetteur a changé de base (<see cref="RemoteClock.Epoch"/>). Sans effet sans instantané.</summary>
        public void Restart(double time)
        {
            if (_samples.Count > 0)
            {
                Sample last = _samples[_samples.Count - 1];
                Restart(time, new TrackPose<TPayload>(last.Position, last.Rotation, last.Payload, false));
            }
        }

        /// <summary>Repart de zéro avec la seule pose <paramref name="pose"/>, datée <paramref name="time"/>.</summary>
        public void Restart(double time, in TrackPose<TPayload> pose)
        {
            _samples.Clear();
            _rendered = double.NegativeInfinity;
            Add(time, pose.Position, pose.Rotation, pose.Payload);
        }

        /// <summary>Pose à la date <paramref name="time"/>. Faux sans aucun instantané.</summary>
        public bool TrySample(double time, out TrackPose<TPayload> pose)
        {
            pose = default;
            if (_samples.Count == 0 || double.IsNaN(time))
            {
                return false;
            }

            _rendered = Math.Max(_rendered, time);
            Prune(time);
            Sample first = _samples[0];
            if (time <= first.Time)
            {
                pose = new TrackPose<TPayload>(first.Position, first.Rotation, first.Payload, false);
                return true;
            }

            Sample last = _samples[_samples.Count - 1];
            if (time >= last.Time)
            {
                pose = Extrapolate(time, last);
                return true;
            }

            int i = 0;
            while (_samples[i + 1].Time <= time)
            {
                i++;
            }

            Sample a = _samples[i];
            Sample b = _samples[i + 1];
            float t = (float)((time - a.Time) / (b.Time - a.Time));
            pose = new TrackPose<TPayload>(Vector3.Lerp(a.Position, b.Position, t), Quaternion.Slerp(a.Rotation, b.Rotation, t), a.Payload, false);
            return true;
        }

        private TrackPose<TPayload> Extrapolate(double time, Sample last)
        {
            if (_samples.Count < 2)
            {
                return new TrackPose<TPayload>(last.Position, last.Rotation, last.Payload, time > last.Time);
            }

            Sample before = _samples[_samples.Count - 2];
            float span = (float)(last.Time - before.Time);
            Vector3 velocity = (last.Position - before.Position) / span;
            float ahead = (float)Math.Min(time - last.Time, MaxExtrapolationSeconds);
            return new TrackPose<TPayload>(last.Position + (velocity * ahead), Turn(before.Rotation, last.Rotation, ahead / span), last.Payload, time > last.Time);
        }

        /// <summary>Prolonge la rotation de <paramref name="from"/> à <paramref name="to"/> de <paramref name="fraction"/>
        /// fois sa valeur, par le chemin le plus court : vitesse angulaire constante, comme la position.</summary>
        private static Quaternion Turn(Quaternion from, Quaternion to, float fraction)
        {
            Quaternion delta = to * Quaternion.Inverse(from);
            if (delta.W < 0)
            {
                delta = Quaternion.Negate(delta);
            }

            float sinHalf = new Vector3(delta.X, delta.Y, delta.Z).Length();
            if (sinHalf < 1e-6f)
            {
                return to;
            }

            float angle = 2 * (float)Math.Atan2(sinHalf, delta.W);
            var axis = new Vector3(delta.X, delta.Y, delta.Z) / sinHalf;
            return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, angle * fraction) * to);
        }

        /// <summary>Garde le dernier instantané antérieur à la date rendue, et celui d'avant pour la vitesse.</summary>
        private void Prune(double time)
        {
            int keep = 0;
            while (keep + 2 < _samples.Count && _samples[keep + 2].Time <= time)
            {
                keep++;
            }

            if (keep > 0)
            {
                _samples.RemoveRange(0, keep);
            }
        }

        private readonly struct Sample
        {
            public static readonly IComparer<Sample> ByTime = Comparer<Sample>.Create((x, y) => x.Time.CompareTo(y.Time));

            public Sample(double time, Vector3 position = default, Quaternion rotation = default, TPayload payload = default)
            {
                Time = time;
                Position = position;
                Rotation = rotation;
                Payload = payload;
            }

            public double Time { get; }

            public Vector3 Position { get; }

            public Quaternion Rotation { get; }

            public TPayload Payload { get; }
        }
    }
}
