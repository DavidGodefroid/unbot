using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Testing
{
    /// <summary>Pose de joueur pilotée par le test. Par défaut : suivi actif, lumière
    /// suffisante, immobile, regard vers +Z.</summary>
    public sealed class FakePlayerPose : IPlayerPose
    {
        public FakePlayerPose(Vector3 position)
        {
            Position = position;
        }

        /// <inheritdoc />
        public bool IsTracking { get; set; } = true;

        /// <inheritdoc />
        public bool IsLightSufficient { get; set; } = true;

        /// <inheritdoc />
        public Vector3 Position { get; set; }

        /// <inheritdoc />
        public Quaternion Rotation { get; set; } = Quaternion.Identity;

        /// <inheritdoc />
        public Vector3 Velocity { get; set; }

        /// <summary>Déplace le joueur à vitesse constante pendant <paramref name="seconds"/>
        /// secondes et met <see cref="Velocity"/> à jour.</summary>
        public void Move(Vector3 velocity, float seconds)
        {
            Velocity = velocity;
            Position += velocity * seconds;
        }

        /// <summary>Tourne la caméra pour que son axe +Z vise <paramref name="target"/>. Sans
        /// effet si la cible est la position de la caméra ou n'est pas finie.</summary>
        public void LookAt(Vector3 target)
        {
            Vector3 direction = Vector3.Normalize(target - Position);
            if (!float.IsFinite(direction.X + direction.Y + direction.Z))
            {
                return;
            }

            float yaw = MathF.Atan2(direction.X, direction.Z);
            float pitch = -MathF.Asin(direction.Y);
            Rotation = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f);
        }
    }
}
