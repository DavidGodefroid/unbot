using System;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Générateur PCG32 (PCG-XSH-RR 64/32, M. O'Neill, pcg-random.org) : état de 64 bits,
    /// sortie de 32 bits. Uniquement de l'arithmétique entière, donc la même graine donne la
    /// même suite sur toutes les plateformes. Non cryptographique.
    /// </summary>
    public sealed class SeededRandom : IRandom
    {
        private const ulong Multiplier = 6364136223846793005UL;
        private const ulong DefaultStream = 0xDA3E39CB94B95BDBUL;

        private readonly ulong _increment;
        private ulong _state;

        /// <summary>Crée un générateur sur le flux par défaut.</summary>
        public SeededRandom(ulong seed)
            : this(seed, DefaultStream)
        {
        }

        /// <summary>Crée un générateur sur un flux donné : deux flux différents donnent des
        /// suites indépendantes pour une même graine (un flux par sous-système, par exemple).</summary>
        public SeededRandom(ulong seed, ulong stream)
        {
            unchecked
            {
                _increment = (stream << 1) | 1UL;
                _state = 0UL;
                NextUInt();
                _state += seed;
                NextUInt();
            }
        }

        /// <inheritdoc />
        public uint NextUInt()
        {
            unchecked
            {
                ulong old = _state;
                _state = (old * Multiplier) + _increment;
                uint xorShifted = (uint)(((old >> 18) ^ old) >> 27);
                int rotation = (int)(old >> 59);
                return (xorShifted >> rotation) | (xorShifted << (-rotation & 31));
            }
        }

        /// <inheritdoc />
        /// <remarks>Sans biais : tirage par rejet.</remarks>
        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive), "L'intervalle est vide.");
            }

            unchecked
            {
                uint range = (uint)((long)maxExclusive - minInclusive);
                uint threshold = (0u - range) % range;
                uint value;
                do
                {
                    value = NextUInt();
                }
                while (value < threshold);

                return (int)(minInclusive + (long)(value % range));
            }
        }

        /// <inheritdoc />
        /// <remarks>24 bits de poids fort : toutes les valeurs sont exactes en simple précision.</remarks>
        public float NextFloat()
        {
            return (NextUInt() >> 8) * (1f / 16777216f);
        }
    }
}
