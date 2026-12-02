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

        /// <summary>Repli des pattes à couvert : le pied glisse vers le corps de cette part de sa
        /// portée horizontale, le genou monte ; durée du repli et du dépli (s).</summary>
        public const float FoldShare = 0.5f;
        public const float CrouchSeconds = 0.4f;

        /// <summary>Repli des pattes au plus fort du tassement de l'atterrissage, en part du repli à couvert.</summary>
        public const float LandingFold = 0.6f;

        /// <summary>Allure (part de la demi-vitesse du type) sous laquelle le robot est à l'arrêt.</summary>
        public const float StillWalk = 0.05f;

        public const float RotorTurnsPerSecond = 12f;

        /// <summary>Côtés du disque d'un rotor (<see cref="RobotModels"/>) : sa symétrie.</summary>
        public const int RotorSides = 6;

        /// <summary>Rotation affichée d'un rotor par image au plus, en part de sa période de symétrie :
        /// au-delà, l'œil le voit tourner à l'envers ou s'arrêter (repliement).</summary>
        public const float MaxRotorStepShare = 0.4f;

        /// <summary>Inclinaison de l'Éclaireur à pleine vitesse (radians).</summary>
        public const float MaxTiltRadians = 0.3f;

        private bool[] _lifted;

        /// <summary>Par cuisse : son tibia (−1 sans), et, dans le plan de la patte (x vers l'extérieur,
        /// y vers le haut), la cuisse de la hanche au genou et le tibia du genou au pied, au repos.</summary>
        private int[] _shinOf;
        private Vector2[] _thigh;
        private Vector2[] _shin;

        /// <summary>Repli à couvert, de 0 (debout) à 1 (replié) : suit l'état sur <see cref="CrouchSeconds"/>.</summary>
        private float _cover;

        /// <summary>Pattes (cuisses) du modèle, comptées une fois.</summary>
        private int _legs;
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
            int count = Model.Segments.Count;
            _lifted = new bool[count];
            _shinOf = new int[count];
            _thigh = new Vector2[count];
            _shin = new Vector2[count];
            Array.Fill(_shinOf, -1);
            for (int s = 0; s < count; s++)
            {
                _legs += Model.Segments[s].Kind == SegmentKind.Leg ? 1 : 0;
                ModelSegment shin = Model.Segments[s];
                if (shin.Kind != SegmentKind.Shin)
                {
                    continue;
                }

                // Pied : le bas du volume le plus bas du tibia.
                Vector3 foot = new Vector3(float.NaN);
                foreach (ModelPart part in Model.Parts)
                {
                    if (part.Segment == s && !(part.Min.Y >= foot.Y))
                    {
                        foot = new Vector3(part.Center.X, part.Min.Y, part.Center.Z);
                    }
                }

                Vector3 hip = Model.Segments[shin.Parent].Pivot;
                _shinOf[shin.Parent] = s;
                _thigh[shin.Parent] = Plane(hip, shin.Pivot - hip);
                _shin[shin.Parent] = Plane(hip, foot - shin.Pivot);
            }
        }

        /// <summary>Vecteur exprimé dans le plan vertical de la patte dont la hanche est en <paramref name="hip"/>.</summary>
        private static Vector2 Plane(Vector3 hip, Vector3 v)
        {
            var radial = new Vector2(hip.X, hip.Z);
            radial = radial.LengthSquared() > 1e-8f ? Vector2.Normalize(radial) : Vector2.UnitY;
            return new Vector2((v.X * radial.X) + (v.Z * radial.Y), v.Y);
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
            float walk = still ? 0f : Math.Clamp(_speed / MathF.Max(0.1f, 0.5f * Model.Config.SpeedMetersPerSecond), 0f, 1f);

            // À couvert, les pattes ne se replient qu'à l'arrêt (pas en marchant vers l'abri), et se
            // déplient sur la même durée en sortant ; repliées, elles ne marchent plus.
            bool crouch = display.Animation == RobotAnimation.Covering && walk < StillWalk;
            _cover = Math.Clamp(_cover + ((crouch ? 1f : -1f) * dt / CrouchSeconds), 0f, 1f);
            walk *= 1f - _cover;
            float phase = _distance / (StrideRadii * Model.Config.BodyRadiusMeters);
            if (Model.Config.Flies)
            {
                Hover(dt, walk, !still);
                return;
            }

            // Boucles indexées seulement : un foreach sur IReadOnlyList alloue son énumérateur.
            int legs = _legs;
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
            float step = MathF.Min(dt * 2f * MathF.PI * RotorTurnsPerSecond, MaxRotorStepShare * 2f * MathF.PI / RotorSides);
            _rotorAngle = (_rotorAngle + (step * _rotorSpeed)) % (2f * MathF.PI);
            for (int i = 0; i < _offset.Length; i++)
            {
                if (Model.Segments[i].Kind == SegmentKind.Rotor)
                {
                    _turn[i] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Model.Segments[i].Index % 2 == 0 ? _rotorAngle : -_rotorAngle);
                }
            }
        }

        /// <summary>Repli à couvert lissé, de 0 à 1.</summary>
        private float CoverFold => _cover * _cover * (3f - (2f * _cover));

        /// <summary>Repli des pattes au genou, de 0 à 1 : chaque pied glisse au sol vers le corps de
        /// <see cref="FoldShare"/> de sa portée et le genou monte (cinématique inverse à deux
        /// segments). Le corps, donc la cage et le point faible, ne bougent pas : la sphère touchable
        /// de <c>Game.Core</c> reste où elle est.</summary>
        private void Fold(float amount)
        {
            if (!(amount > 0f))
            {
                return;
            }

            for (int i = 0; i < _shinOf.Length; i++)
            {
                int shin = _shinOf[i];
                if (shin < 0)
                {
                    continue;
                }

                Vector2 thigh = _thigh[i], rest = thigh + _shin[i];
                float a = thigh.Length(), b = _shin[i].Length();
                var foot = new Vector2(rest.X * (1f - (FoldShare * Math.Clamp(amount, 0f, 1f))), rest.Y);
                float d = Math.Clamp(foot.Length(), MathF.Abs(a - b) + 1e-4f, a + b - 1e-4f);
                float bend = MathF.Acos(Math.Clamp(((a * a) + (d * d) - (b * b)) / (2f * a * d), -1f, 1f));

                // Le genou reste du même côté de la droite hanche–pied qu'au repos.
                float side = (rest.X * thigh.Y) - (rest.Y * thigh.X) >= 0f ? 1f : -1f;
                float kneeAngle = MathF.Atan2(foot.Y, foot.X) + (side * bend);
                var knee = new Vector2(MathF.Cos(kneeAngle), MathF.Sin(kneeAngle)) * a;
                float turnThigh = Wrap(kneeAngle - MathF.Atan2(thigh.Y, thigh.X));
                float turnShin = Wrap(Angle(foot - knee) - Angle(_shin[i]));
                _turn[i] *= Raise(i, turnThigh);
                _turn[shin] = Raise(i, turnShin - turnThigh);
            }
        }

        private static float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);

        private static float Wrap(float angle)
        {
            angle %= 2f * MathF.PI;
            return angle > MathF.PI ? angle - (2f * MathF.PI) : angle < -MathF.PI ? angle + (2f * MathF.PI) : angle;
        }
    }
}
