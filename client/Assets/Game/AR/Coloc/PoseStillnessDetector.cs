using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Immobilité du téléphone de l'hôte d'après sa pose AR (ADR 0011, point 4) : immobile quand,
    /// sur une fenêtre de <see cref="Duration"/> secondes sans trou, aucune pose ne s'écarte de
    /// la dernière de plus de <see cref="MaxDistance"/> ni de <see cref="MaxAngle"/>.
    /// L'accéléromètre seul ne voit pas une rotation lente autour de la verticale : la
    /// gravité ne bouge pas dans les axes du téléphone.
    /// </summary>
    public sealed class PoseStillnessDetector
    {
        /// <summary>ADR 0011 : 5 mm.</summary>
        public const float DefaultMaxDistance = 0.005f;

        /// <summary>ADR 0011 : 0,3°, en radians.</summary>
        public const float DefaultMaxAngle = 0.3f * MathF.PI / 180f;

        /// <summary>ADR 0011 : 0,5 s.</summary>
        public const float DefaultDuration = 0.5f;

        /// <summary>Un trou plus long entre deux poses, en secondes, efface la fenêtre.</summary>
        public const float MaxGap = 0.2f;

        readonly Queue<(double Time, Pose Pose)> _window = new Queue<(double, Pose)>();
        double _windowStart = double.NaN;
        double _lastTime = double.NaN;

        public PoseStillnessDetector(float maxDistance = DefaultMaxDistance, float maxAngle = DefaultMaxAngle, float duration = DefaultDuration)
        {
            if (!(maxDistance > 0f) || !(maxAngle > 0f) || !(duration > 0f) || float.IsInfinity(maxDistance + maxAngle + duration))
            {
                throw new ArgumentOutOfRangeException(nameof(maxDistance), "Seuils ou durée d'immobilité hors domaine.");
            }

            MaxDistance = maxDistance;
            MaxAngle = maxAngle;
            Duration = duration;
        }

        public float MaxDistance { get; }

        public float MaxAngle { get; }

        public float Duration { get; }

        /// <summary>Vrai quand la pose n'a pas bougé depuis au moins <see cref="Duration"/>.</summary>
        public bool IsStill { get; private set; }

        public void Reset()
        {
            _window.Clear();
            _windowStart = double.NaN;
            _lastTime = double.NaN;
            IsStill = false;
        }

        /// <summary>Ajoute une pose suivie de la caméra (ou du code).</summary>
        /// <param name="time">Instant de l'image, en secondes, croissant.</param>
        /// <param name="pose">Pose dans le repère du jeu.</param>
        public void Add(double time, Pose pose)
        {
            if (double.IsNaN(time) || double.IsInfinity(time) || !AlignmentEstimator.IsUsable(pose))
            {
                Reset();
                return;
            }

            if (_window.Count > 0 && (time <= _lastTime || time - _lastTime > MaxGap))
            {
                Reset();
            }

            if (_window.Count == 0)
            {
                _windowStart = time;
            }

            _window.Enqueue((time, pose));
            while (_window.Count > 1 && time - _window.Peek().Time > Duration)
            {
                _window.Dequeue();
            }

            _lastTime = time;
            IsStill = time - _windowStart >= Duration && AllNear(pose);
        }

        bool AllNear(Pose latest)
        {
            Quaternion q = Quaternion.Normalize(latest.Rotation);
            foreach ((double _, Pose p) in _window)
            {
                // Angle de q × p⁻¹ par atan2, précis aux petits angles (acos ne l'est pas en float).
                Quaternion d = q * Quaternion.Conjugate(Quaternion.Normalize(p.Rotation));
                float angle = 2f * MathF.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), MathF.Abs(d.W));
                if (!(Vector3.Distance(p.Position, latest.Position) <= MaxDistance) || !(angle <= MaxAngle))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
