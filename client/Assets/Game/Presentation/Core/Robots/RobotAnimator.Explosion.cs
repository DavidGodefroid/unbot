using System;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Destruction : les segments deviennent des éclats.</summary>
    public sealed partial class RobotAnimator
    {
        private const float Gravity = 9.81f;

        /// <summary>Destruction en éclats : chaque segment part dans sa direction (tirée de
        /// l'identifiant du robot, donc identique à chaque image), tombe, tourne, sans passer sous
        /// le sol ; tout rétrécit sur le dernier quart. Les yeux s'éteignent.</summary>
        partial void Explode(float progress, uint id, float baseHeight)
        {
            float t = Math.Clamp(progress, 0f, 1f) * _robots.DestroyedDurationSeconds;
            float speed = 2f * Model.Config.BodyRadiusMeters / MathF.Max(0.1f, _robots.DestroyedDurationSeconds);
            for (int i = 0; i < Segments.Length; i++)
            {
                Vector3 direction = Debris.Direction(id, i);
                Vector3 offset = (direction * speed * t * (i == 0 ? 0.3f : 1f)) + new Vector3(0f, (speed * t) - (0.5f * Gravity * t * t), 0f);
                Vector3 position = Segments[i].Position + offset;

                // Le sol est à −baseHeight dans le repère de la base du corps.
                position.Y = MathF.Max(position.Y, -baseHeight);
                Quaternion spin = Quaternion.CreateFromAxisAngle(Debris.Axis(id, i), 6f * t);
                Segments[i] = new SegmentPose(position, Quaternion.Normalize(spin * Segments[i].Rotation));
            }

            Scale = progress < 0.75f ? 1f : Math.Clamp((1f - progress) / 0.25f, 0f, 1f);
            EyeGlow = 0f;
            WeakGlow = MathF.Max(0f, 1f - (4f * progress));
        }
    }
}
