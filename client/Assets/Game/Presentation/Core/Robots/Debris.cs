using System;
using System.Numerics;

namespace Game.Presentation
{
    /// <summary>Tirages déterministes des éclats d'une explosion : même robot, même éclat, même
    /// trajectoire à chaque image et sur chaque appareil (aucun <c>System.Random</c>).</summary>
    public static class Debris
    {
        /// <summary>Mélange entier de l'identifiant du robot, du rang de l'éclat et d'un sel.</summary>
        public static uint Hash(uint id, int index, uint salt)
        {
            unchecked
            {
                uint x = (id * 0x9E3779B1u) ^ ((uint)index * 0x85EBCA77u) ^ (salt * 0xC2B2AE3Du);
                x ^= x >> 16;
                x *= 0x7FEB352Du;
                x ^= x >> 15;
                x *= 0x846CA68Bu;
                x ^= x >> 16;
                return x;
            }
        }

        /// <summary>Réel dans [0, 1).</summary>
        public static float Unit(uint id, int index, uint salt) => (Hash(id, index, salt) & 0xFFFFFFu) / 16777216f;

        /// <summary>Direction horizontale unitaire.</summary>
        public static Vector3 Direction(uint id, int index)
        {
            float angle = 2f * MathF.PI * Unit(id, index, 1u);
            return new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle));
        }

        /// <summary>Axe de rotation unitaire.</summary>
        public static Vector3 Axis(uint id, int index)
        {
            var axis = new Vector3(Unit(id, index, 2u) - 0.5f, Unit(id, index, 3u) - 0.5f, Unit(id, index, 4u) - 0.5f);
            return axis.LengthSquared() > 1e-6f ? Vector3.Normalize(axis) : Vector3.UnitY;
        }
    }
}
