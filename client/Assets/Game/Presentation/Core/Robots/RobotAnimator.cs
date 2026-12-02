using System;
using System.Numerics;
using Game.Core.Balance;

namespace Game.Presentation
{
    /// <summary>Pose d'un segment dans le repère de la base du corps : là où placer son pivot, et sa rotation.</summary>
    public readonly struct SegmentPose
    {
        public SegmentPose(Vector3 position, Quaternion rotation)
        {
            Position = position;
            Rotation = rotation;
        }

        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
    }

    /// <summary>
    /// Animation procédurale d'un robot, en C# pur, choisie par l'animation de l'annexe B que donne
    /// <see cref="RobotDisplay.Animation"/> : largage, marche ou vol, mise à couvert, visée, tir et
    /// destruction en éclats. Une instance par robot affiché, créée une fois ; <see cref="Update"/>
    /// n'alloue rien. Les durées viennent de <c>balance/</c> (largage, explosion, intervalle de
    /// rafale, vitesse) ; les amplitudes ci-dessous sont des réglages d'affichage, en fraction des
    /// cotes du robot.
    /// </summary>
    public sealed partial class RobotAnimator
    {
        /// <summary>Hauteur de chute du largage, en hauteurs de corps (au moins 1,5 m).</summary>
        public const float DropBodies = 1.5f;

        /// <summary>Recul du canon au tir, en rayons de corps, et sa constante de retour (s).</summary>
        public const float RecoilRadii = 0.25f;
        public const float RecoilSeconds = 0.06f;

        /// <summary>Secousse du corps au plus gros tir, en rayons du point faible : le point faible
        /// affiché ne s'écarte jamais de plus d'un quart de rayon de la sphère touchable.</summary>
        public const float MaxShakeWeakRadii = 0.2f;

        /// <summary>Durée de l'éclat d'un impact (s).</summary>
        public const float HitFlashSeconds = 0.15f;

        private readonly RobotsConfig _robots;
        private readonly Vector3[] _offset;
        private readonly Quaternion[] _turn;
        private float _time;
        private int _lastHealth = -1;
        private float _maxDamage;
        private float _rotorSpeed = 1f;
        private float _landing;
        private float _arrival = -1f;

        public RobotAnimator(RobotModel model, RobotsConfig robots)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _robots = robots ?? throw new ArgumentNullException(nameof(robots));
            FallShare = robots.ArrivalDurationSeconds > 0f ? Math.Clamp(robots.ArrivalInvulnerableSeconds / robots.ArrivalDurationSeconds, 0f, 1f) : 0f;
            Segments = new SegmentPose[model.Segments.Count];
            _offset = new Vector3[model.Segments.Count];
            _turn = new Quaternion[model.Segments.Count];
            foreach (RobotConfig config in robots.All)
            {
                _maxDamage = MathF.Max(_maxDamage, config.DamagePerShot);
            }

            Prepare();
            Reset();
        }

        public RobotModel Model { get; }

        /// <summary>Part du largage passée à tomber : <c>arrival.invulnerable_s / arrival.duration_s</c>.
        /// Le robot touche le sol à l'instant où <c>Game.Core</c> le rend touchable ; le reste du
        /// largage amortit l'atterrissage, pattes pliées, corps en place.</summary>
        public float FallShare { get; }

        /// <summary>Vrai à l'image où le largage touche le sol : le son d'atterrissage part de là
        /// (<see cref="FeedbackRouter.RobotLanded"/>), pas de la fin de l'état Arrivée.</summary>
        public bool Landed { get; private set; }

        /// <summary>Pose de chaque segment, même ordre que <see cref="RobotModel.Segments"/>.</summary>
        public SegmentPose[] Segments { get; }

        /// <summary>Échelle de tout le robot : 1, puis vers 0 à la fin de l'explosion.</summary>
        public float Scale { get; private set; }

        /// <summary>Intensité des yeux : 0 éteints, 1 normale ; pulse pendant la visée.</summary>
        public float EyeGlow { get; private set; }

        /// <summary>Intensité du point faible : 1 normale, jusqu'à 2,5 à l'impact.</summary>
        public float WeakGlow { get; private set; }

        /// <summary>De 1 à l'impact vers 0 (<see cref="HitFlashSeconds"/>).</summary>
        public float HitFlash { get; private set; }

        /// <summary>Recul courant du canon, en mètres.</summary>
        public float Recoil { get; private set; }

        public void Update(RobotDisplay display, float alpha, float deltaSeconds)
        {
            _ = display ?? throw new ArgumentNullException(nameof(display));
            float dt = float.IsNaN(deltaSeconds) ? 0f : Math.Clamp(deltaSeconds, 0f, 0.25f);
            _time += dt;
            Array.Clear(_offset, 0, _offset.Length);
            Array.Fill(_turn, Quaternion.Identity);

            Scale = 1f;
            EyeGlow = 1f;
            Recoil = 0f;
            if (_lastHealth >= 0 && display.Health < _lastHealth)
            {
                HitFlash = 1f;
            }
            else
            {
                HitFlash *= MathF.Exp(-dt / HitFlashSeconds);
            }

            _lastHealth = display.Health;
            WeakGlow = 1f + (1.5f * HitFlash);
            Vector3 position = display.DisplayPosition(alpha);
            _landing = 0f;
            float arrival = display.Animation == RobotAnimation.Arriving ? display.Progress : -1f;
            Landed = arrival >= FallShare && _arrival < FallShare;
            _arrival = arrival;
            Move(display, position, dt);
            switch (display.Animation)
            {
                case RobotAnimation.Arriving:
                    Arrive(display.Progress);
                    break;
                case RobotAnimation.Aiming:
                    EyeGlow = 0.7f + (0.3f * MathF.Abs(MathF.Sin(MathF.PI * (2f + (6f * display.Progress)) * _time)));
                    break;
                case RobotAnimation.Firing:
                    Fire(display.StateSeconds);
                    break;
            }

            Fold(MathF.Max(CoverFold, _landing));
            EyeGlow *= 1f - (0.5f * CoverFold);
            Compose();
            if (display.Animation == RobotAnimation.Destroyed)
            {
                Explode(display.Progress, display.Id, position.Y + display.BaseOffset);
            }
        }

        /// <summary>Position et rotation d'un segment dans la pose courante.</summary>
        public SegmentPose PoseOf(int segment) => Segments[segment];

        private void Reset()
        {
            for (int i = 0; i < Segments.Length; i++)
            {
                Segments[i] = new SegmentPose(Model.Segments[i].Pivot, Quaternion.Identity);
            }

            Scale = 1f;
            EyeGlow = 1f;
            WeakGlow = 1f;
        }

        /// <summary>Largage : chute accélérée, puis tassement à l'atterrissage, les pattes pliées au
        /// genou sans que le corps descende ; les yeux s'allument.</summary>
        private void Arrive(float progress)
        {
            float fall = FallShare > 0f ? Math.Clamp(progress / FallShare, 0f, 1f) : 1f;
            float drop = MathF.Max(1.5f, DropBodies * Model.Config.BodyHeightMeters) * (1f - (fall * fall));
            float squash = progress > FallShare && FallShare < 1f ? MathF.Sin(MathF.PI * Math.Clamp((progress - FallShare) / (1f - FallShare), 0f, 1f)) : 0f;
            _offset[0].Y += drop;
            _landing = LandingFold * squash;
            EyeGlow = Math.Clamp(progress, 0f, 1f);
            _rotorSpeed = EyeGlow;
        }

        /// <summary>Tir : chaque balle de la rafale part à <c>k × burst_interval_s</c> de l'entrée
        /// dans l'état (<c>Game.Core</c>) ; le canon recule puis revient.</summary>
        private void Fire(float stateSeconds)
        {
            float since = ShotAge(stateSeconds);
            Recoil = since < float.PositiveInfinity ? RecoilRadii * Model.Config.BodyRadiusMeters * MathF.Exp(-since / RecoilSeconds) : 0f;
            for (int i = 0; i < _offset.Length; i++)
            {
                if (Model.Segments[i].Kind == SegmentKind.Gun)
                {
                    _offset[i].Z -= Recoil;
                }
            }

            // Une arme lourde secoue tout l'engin, d'autant plus que le tir est lourd, mais jamais assez
            // pour que le point faible affiché quitte la sphère touchable.
            float share = MathF.Min(0.5f * Model.Config.DamagePerShot / MathF.Max(1f, _maxDamage), MaxShakeWeakRadii * Model.Config.WeakPointRadiusMeters / (RecoilRadii * Model.Config.BodyRadiusMeters));
            _offset[0].Z -= Recoil * share;
        }

        /// <summary>Secondes depuis la dernière balle tirée, l'infini avant la première.</summary>
        public float ShotAge(float stateSeconds)
        {
            if (stateSeconds < 0f || float.IsNaN(stateSeconds))
            {
                return float.PositiveInfinity;
            }

            float interval = _robots.BurstIntervalSeconds;
            int last = interval > 0f ? (int)MathF.Floor((stateSeconds / interval) + 1e-3f) : 0;
            last = Math.Min(last, Math.Max(1, Model.Config.ShotsPerBurst) - 1);
            return MathF.Max(0f, stateSeconds - (last * interval));
        }

        /// <summary>Composition : chaque segment suit son porteur (les porteurs viennent d'abord).</summary>
        private void Compose()
        {
            for (int i = 0; i < Segments.Length; i++)
            {
                ModelSegment segment = Model.Segments[i];
                if (segment.Parent < 0)
                {
                    Segments[i] = new SegmentPose(segment.Pivot + _offset[i], _turn[i]);
                    continue;
                }

                SegmentPose parent = Segments[segment.Parent];
                Vector3 rest = segment.Pivot - Model.Segments[segment.Parent].Pivot + _offset[i];
                Segments[i] = new SegmentPose(parent.Position + Vector3.Transform(rest, parent.Rotation), Quaternion.Normalize(parent.Rotation * _turn[i]));
            }
        }

        /// <summary>Préparation propre aux déplacements (<c>RobotAnimator.Gait.cs</c>).</summary>
        partial void Prepare();

        /// <summary>Marche, roulement ou vol, selon le déplacement entre deux images.</summary>
        partial void Move(RobotDisplay display, Vector3 position, float dt);

        /// <summary>Destruction en éclats (<c>RobotAnimator.Explosion.cs</c>).</summary>
        partial void Explode(float progress, uint id, float baseHeight);
    }
}
