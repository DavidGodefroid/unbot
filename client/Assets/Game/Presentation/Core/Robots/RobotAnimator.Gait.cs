using System;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Déplacement : pattes, chenille, vol stationnaire, rotors, mise à couvert.</summary>
    public sealed partial class RobotAnimator
    {
        /// <summary>Longueur d'un cycle de pas, en rayons de corps.</summary>
        public const float StrideRadii = 2.5f;

        /// <summary>Balancement d'une patte autour de la verticale, et levée du pied (radians).</summary>
        public const float SwingRadians = 0.35f;
        public const float LiftRadians = 0.3f;

        /// <summary>Repli des pattes à couvert (radians) et durée de la descente (s).</summary>
        public const float CrouchRadians = 0.5f;
        public const float CrouchSeconds = 0.4f;

        public const float RotorTurnsPerSecond = 12f;

        /// <summary>Inclinaison de l'Éclaireur à pleine vitesse (radians).</summary>
        public const float MaxTiltRadians = 0.3f;

        private bool[] _lifted;

        /// <summary>Par patte : distance horizontale de la hanche au pied (x) et hauteur de la hanche au-dessus du sol (y).</summary>
        private Vector2[] _reach;
        private Vector3 _lastPosition;
        private bool _hasPosition;
        private float _distance;
        private float _speed;
        private float _rotorAngle;

        /// <summary>Pieds (ou maillons de chenille) posés pendant la dernière mise à jour : un pas mécanique chacun.</summary>
        public int StepsLanded { get; private set; }

        /// <summary>Vitesse horizontale lissée, en m/s.</summary>
        public float Speed => _speed;

        /// <summary>Distance parcourue au sol depuis la création.</summary>
        public float Distance => _distance;

        /// <summary>Rotation d'une patte autour de l'axe horizontal tangent : un angle positif lève le pied vers l'extérieur.</summary>
        private Quaternion Raise(int segment, float radians)
        {
            Vector3 pivot = Model.Segments[segment].Pivot;
            var radial = new Vector3(pivot.X, 0f, pivot.Z);
            radial = radial.LengthSquared() > 1e-8f ? Vector3.Normalize(radial) : Vector3.UnitZ;
            return Quaternion.CreateFromAxisAngle(Vector3.Cross(radial, Vector3.UnitY), radians);
        }

        partial void Prepare()
        {
            _lifted = new bool[Model.Segments.Count];
            _reach = new Vector2[Model.Segments.Count];
            foreach (ModelPart part in Model.Parts)
            {
                ModelSegment segment = Model.Segments[part.Segment];
                if (segment.Kind == SegmentKind.Leg && segment.Pivot.Y - part.Min.Y > _reach[part.Segment].Y)
                {
                    Vector3 offset = part.Center - segment.Pivot;
                    _reach[part.Segment] = new Vector2(new Vector2(offset.X, offset.Z).Length(), segment.Pivot.Y - part.Min.Y);
                }
            }
        }

        partial void Move(RobotDisplay display, Vector3 position, float dt)
        {
            StepsLanded = 0;
            Vector3 delta = _hasPosition ? position - _lastPosition : Vector3.Zero;
            _lastPosition = position;
            _hasPosition = true;
            bool still = display.Animation == RobotAnimation.Arriving || display.Animation == RobotAnimation.Destroyed;
            float moved = still ? 0f : new Vector2(delta.X, delta.Z).Length();
            if (dt > 0f)
            {
                _speed += ((moved / dt) - _speed) * (1f - MathF.Exp(-dt / 0.15f));
            }

            _distance += moved;
            _rotorSpeed = display.Animation == RobotAnimation.Destroyed ? 0f : 1f;
            float walk = Math.Clamp(_speed / MathF.Max(0.1f, 0.5f * Model.Config.SpeedMetersPerSecond), 0f, 1f);
            float phase = _distance / (StrideRadii * Model.Config.BodyRadiusMeters);
            if (Model.Config.Flies)
            {
                Hover(dt, walk, !still);
                return;
            }

            int legs = 0;
            foreach (ModelSegment segment in Model.Segments)
            {
                legs += segment.Kind == SegmentKind.Leg ? 1 : 0;
            }

            for (int i = 0; i < _offset.Length; i++)
            {
                ModelSegment segment = Model.Segments[i];
                if (segment.Kind == SegmentKind.Leg)
                {
                    // Quatre pattes : par paires diagonales ; trois : l'une après l'autre.
                    float offset = legs == 4 ? (segment.Index % 2) * 0.5f : (float)segment.Index / legs;
                    float angle = 2f * MathF.PI * (phase + offset);
                    float lift = MathF.Max(0f, MathF.Cos(angle)) * walk;
                    _turn[i] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, SwingRadians * MathF.Sin(angle) * walk) * Raise(i, LiftRadians * lift);
                    bool lifted = lift > 0.05f;
                    StepsLanded += _lifted[i] && !lifted ? 1 : 0;
                    _lifted[i] = lifted;
                }
                else if (segment.Kind == SegmentKind.Turret)
                {
                    // Caisson d'un engin à chenille : roulis et cahots ; la chenille reste au sol.
                    _turn[i] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.03f * MathF.Sin(2f * MathF.PI * phase) * walk);
                    _offset[i].Y += 0.01f * Model.HipHeight * MathF.Abs(MathF.Sin(4f * MathF.PI * phase)) * walk;

                    // Chenille : un claquement de maillon à chaque demi-foulée.
                    bool second = (int)MathF.Floor(2f * phase) % 2 == 1;
                    StepsLanded += walk > 0.05f && second != _lifted[i] ? 1 : 0;
                    _lifted[i] = second;
                }
            }
        }

        /// <summary>Vol stationnaire : flottement, inclinaison vers l'avant avec la vitesse, rotors.</summary>
        private void Hover(float dt, float walk, bool bob)
        {
            _offset[0].Y += (bob ? 0.04f : 0f) * Model.Config.BodyHeightMeters * MathF.Sin(2f * MathF.PI * 0.8f * _time);
            _turn[0] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MaxTiltRadians * walk);
            _rotorAngle = (_rotorAngle + (dt * 2f * MathF.PI * RotorTurnsPerSecond * _rotorSpeed)) % (2f * MathF.PI);
            for (int i = 0; i < _offset.Length; i++)
            {
                if (Model.Segments[i].Kind == SegmentKind.Rotor)
                {
                    _turn[i] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Model.Segments[i].Index % 2 == 0 ? _rotorAngle : -_rotorAngle);
                }
            }
        }

        /// <summary>À couvert : les pattes se replient vers l'extérieur et le corps descend d'autant,
        /// pieds au sol ; les yeux baissent.</summary>
        partial void Crouch(float stateSeconds)
        {
            float c = Math.Clamp(stateSeconds / CrouchSeconds, 0f, 1f);
            c = c * c * (3f - (2f * c));
            float theta = CrouchRadians * c, drop = 0f;
            int legs = 0;
            for (int i = 0; i < _offset.Length; i++)
            {
                if (Model.Segments[i].Kind == SegmentKind.Leg)
                {
                    _turn[i] = Raise(i, theta);
                    drop += (_reach[i].Y * (1f - MathF.Cos(theta))) + (_reach[i].X * MathF.Sin(theta));
                    legs++;
                }
            }

            _offset[0].Y -= legs > 0 ? drop / legs : 0f;
            EyeGlow = 1f - (0.5f * c);
        }
    }
}
