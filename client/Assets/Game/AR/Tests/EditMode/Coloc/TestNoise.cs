using System;
using System.Numerics;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Générateur pseudo-aléatoire xorshift : même suite partout, Unity compris.</summary>
    sealed class TestNoise
    {
        uint _state;

        public TestNoise(uint seed)
        {
            _state = seed == 0 ? 0x9E3779B9u : seed;
        }

        /// <summary>Réel uniforme dans [0, 1).</summary>
        public float Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (_state >> 8) * (1f / 16777216f);
        }

        /// <summary>Réel uniforme dans [-1, 1).</summary>
        public float Signed()
        {
            return (2f * Next()) - 1f;
        }

        /// <summary>Vecteur uniforme dans la boule de rayon <paramref name="radius"/>.</summary>
        public Vector3 InBall(float radius)
        {
            while (true)
            {
                var v = new Vector3(Signed(), Signed(), Signed());
                if (v.LengthSquared() <= 1f)
                {
                    return v * radius;
                }
            }
        }

        /// <summary>Pose perturbée : position dans une boule de <paramref name="position"/> m,
        /// rotation d'un angle uniforme dans [0, <paramref name="angle"/>] autour d'un axe au
        /// hasard.</summary>
        public Pose Perturb(Pose pose, float position, float angle)
        {
            Vector3 axis;
            do
            {
                axis = InBall(1f);
            }
            while (axis.LengthSquared() < 1e-4f);

            Quaternion delta = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), Next() * angle);
            return new Pose(pose.Position + InBall(position), Quaternion.Normalize(pose.Rotation * delta));
        }

        /// <summary>Loi normale centrée réduite (Box-Muller).</summary>
        public float Gaussian()
        {
            float u = MathF.Max(Next(), 1e-7f);
            return MathF.Sqrt(-2f * MathF.Log(u)) * MathF.Cos(2f * MathF.PI * Next());
        }

        /// <summary>Pose perturbée par un bruit gaussien : écart type <paramref name="position"/>
        /// sur chaque axe de la position, <paramref name="angle"/> sur chaque composante du
        /// vecteur de rotation. Plus pessimiste que <see cref="Perturb"/> : pas de borne.</summary>
        public Pose PerturbGaussian(Pose pose, float position, float angle)
        {
            var offset = new Vector3(Gaussian(), Gaussian(), Gaussian()) * position;
            var rotation = new Vector3(Gaussian(), Gaussian(), Gaussian()) * angle;
            float length = rotation.Length();
            Quaternion delta = length < 1e-9f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(rotation / length, length);
            return new Pose(pose.Position + offset, Quaternion.Normalize(pose.Rotation * delta));
        }
    }
}
