using System;
using System.Numerics;
using Game.Core.Balance;

namespace Game.Presentation
{
    /// <summary>Laser de visée, repère de la simulation.</summary>
    public readonly struct LaserEffect
    {
        public LaserEffect(bool visible, Vector3 start, Vector3 end, float width, float intensity)
        {
            Visible = visible;
            Start = start;
            End = end;
            Width = width;
            Intensity = intensity;
        }

        public bool Visible { get; }
        public Vector3 Start { get; }
        public Vector3 End { get; }
        public float Width { get; }
        public float Intensity { get; }
    }

    /// <summary>Lueur ponctuelle (éclair de bouche, souffle, impact), repère de la simulation.</summary>
    public readonly struct GlowEffect
    {
        public GlowEffect(Vector3 position, float size, float intensity)
        {
            Position = position;
            Size = size;
            Intensity = intensity;
        }

        public bool Visible => Intensity > 0f && Size > 0f;
        public Vector3 Position { get; }

        /// <summary>Rayon en mètres.</summary>
        public float Size { get; }

        /// <summary>De 0 à 1.</summary>
        public float Intensity { get; }
    }

    /// <summary>Éclat d'explosion, repère de la simulation.</summary>
    public readonly struct ShardEffect
    {
        public ShardEffect(Vector3 position, Quaternion rotation, float size, bool glow)
        {
            Position = position;
            Rotation = rotation;
            Size = size;
            Glow = glow;
        }

        public Vector3 Position { get; }
        public Quaternion Rotation { get; }

        /// <summary>Côté du petit pavé, en mètres.</summary>
        public float Size { get; }

        /// <summary>Braise orange plutôt que métal.</summary>
        public bool Glow { get; }
    }

    /// <summary>
    /// Paramètres purs des effets d'un robot, recalculés à chaque image après son
    /// <see cref="RobotAnimator"/> : laser qui s'épaissit et s'intensifie avec la visée, éclair au
    /// bout du canon à chaque balle, souffle et éclats à la destruction, impact (plus gros et orange
    /// sur le point faible). Les vues Unity ne font que les afficher. Aucune allocation par image.
    /// </summary>
    public sealed class RobotEffects
    {
        public const int ShardCount = 16;
        public const float FlashSeconds = 0.06f;
        public const float LaserMinWidth = 0.004f;
        public const float LaserMaxWidth = 0.012f;

        /// <summary>Part de l'explosion occupée par le souffle.</summary>
        public const float BlastShare = 0.3f;
        public const float ImpactSeconds = 0.12f;
        public const float WeakImpactSeconds = 0.25f;

        /// <summary>Demi-diagonale d'un cube de côté 1 : √3/2.</summary>
        private const float HalfDiagonal = 0.8660254f;

        private readonly RobotsConfig _robots;
        private readonly float _flashSize;
        private int _hitSerial;
        private float _impactAge = float.PositiveInfinity;

        public RobotEffects(RobotModel model, RobotsConfig robots)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _robots = robots ?? throw new ArgumentNullException(nameof(robots));
            float maxDamage = 1f;
            foreach (RobotConfig config in robots.All)
            {
                maxDamage = MathF.Max(maxDamage, config.DamagePerShot);
            }

            // L'éclair grandit avec les dégâts du tir : celui de la Brute écrase celui de l'Éclaireur.
            _flashSize = model.Config.BodyRadiusMeters * (0.3f + (0.4f * model.Config.DamagePerShot / maxDamage));
        }

        /// <summary>Triangles des effets d'un robot au plus : laser (2), trois lueurs en gemme (8 chacune), éclats en pavés.</summary>
        public static int MaxTriangles => 2 + (3 * 8) + (12 * ShardCount);

        public RobotModel Model { get; }
        public LaserEffect Laser { get; private set; }
        public GlowEffect MuzzleFlash { get; private set; }
        public GlowEffect Blast { get; private set; }
        public GlowEffect Impact { get; private set; }
        public bool ImpactOnWeakPoint { get; private set; }
        public ShardEffect[] Shards { get; } = new ShardEffect[ShardCount];

        /// <summary>Éclats à afficher (les premiers de <see cref="Shards"/>).</summary>
        public int ShardsVisible { get; private set; }

        public void Update(RobotDisplay display, RobotAnimator animator, float alpha, float deltaSeconds)
        {
            _ = display ?? throw new ArgumentNullException(nameof(display));
            _ = animator ?? throw new ArgumentNullException(nameof(animator));
            Vector3 position = display.DisplayPosition(alpha);
            Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, display.DisplayYaw(alpha));
            Vector3 World(Vector3 local) => position + new Vector3(0f, display.BaseOffset, 0f) + Vector3.Transform(local, yaw);

            float p = display.Progress;
            // Le laser part du bout du canon affiché (lacet, recul compris), pas de l'axe du corps.
            Laser = new LaserEffect(display.LaserVisible, World(GunTip(animator)), display.LaserEnd, LaserMinWidth + ((LaserMaxWidth - LaserMinWidth) * p), 0.5f + (0.5f * p));

            float age = display.Animation == RobotAnimation.Firing ? animator.ShotAge(display.StateSeconds) : float.PositiveInfinity;
            float flash = age < FlashSeconds ? 1f - (age / FlashSeconds) : 0f;
            MuzzleFlash = new GlowEffect(World(GunTip(animator)), _flashSize * (0.6f + (0.4f * flash)), flash);

            if (display.HitSerial != _hitSerial)
            {
                _hitSerial = display.HitSerial;
                _impactAge = 0f;
                ImpactOnWeakPoint = display.HitWeakPoint;
            }
            else
            {
                _impactAge += float.IsNaN(deltaSeconds) ? 0f : MathF.Max(0f, deltaSeconds);
            }

            float impactSeconds = ImpactOnWeakPoint ? WeakImpactSeconds : ImpactSeconds;
            float impact = _impactAge < impactSeconds ? 1f - (_impactAge / impactSeconds) : 0f;
            float impactSize = ImpactOnWeakPoint ? 2f * Model.Config.WeakPointRadiusMeters : 0.5f * Model.Config.WeakPointRadiusMeters;
            Impact = new GlowEffect(display.HitPosition, impactSize * (1f + (1f - impact)), impact);

            bool destroyed = display.Animation == RobotAnimation.Destroyed;
            float blast = destroyed && p < BlastShare ? 1f - (p / BlastShare) : 0f;
            Vector3 center = World(new Vector3(0f, Model.Config.BodyHeightMeters / 2f, 0f));
            Blast = new GlowEffect(center, Model.Config.BodyRadiusMeters * (1f + (2f * p)), blast);
            ShardsVisible = destroyed && p < 1f ? ShardCount : 0;
            Scatter(display, center, destroyed ? p : 0f);
        }

        /// <summary>Bout du canon dans la pose courante, repère de la base du corps.</summary>
        private Vector3 GunTip(RobotAnimator animator)
        {
            for (int i = 0; i < Model.Segments.Count; i++)
            {
                if (Model.Segments[i].Kind == SegmentKind.Gun)
                {
                    SegmentPose pose = animator.Segments[i];
                    return pose.Position + Vector3.Transform(Model.MuzzleTip - Model.Segments[i].Pivot, pose.Rotation);
                }
            }

            return Model.MuzzleTip;
        }

        /// <summary>Éclats tirés de l'identifiant du robot : partent du centre du corps, retombent ; aucun
        /// coin du pavé ne passe sous le sol (y = 0 dans le repère du jeu, ADR 0001) : son centre reste
        /// au moins à la demi-diagonale <c>Size·√3/2</c>, quelle que soit sa rotation.</summary>
        private void Scatter(RobotDisplay display, Vector3 center, float progress)
        {
            float t = progress * _robots.DestroyedDurationSeconds;
            float r = Model.Config.BodyRadiusMeters;
            for (int i = 0; i < ShardCount; i++)
            {
                float speed = r * (3f + (4f * Debris.Unit(display.Id, i + 100, 5u))) / MathF.Max(0.1f, _robots.DestroyedDurationSeconds);
                Vector3 velocity = (Debris.Direction(display.Id, i + 100) * speed) + new Vector3(0f, speed, 0f);
                Vector3 at = center + (velocity * t) - new Vector3(0f, 4.9f * t * t, 0f);
                float size = r * (0.1f + (0.15f * Debris.Unit(display.Id, i + 100, 6u))) * (1f - (0.5f * progress));
                at.Y = MathF.Max(at.Y, size * HalfDiagonal);
                Shards[i] = new ShardEffect(at, Quaternion.CreateFromAxisAngle(Debris.Axis(display.Id, i + 100), 9f * t), size, i % 4 == 0);
            }
        }
    }
}
