using Game.Core.Contracts;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Hasard de test déterministe (xorshift32 brouillé par la graine). Local à ces tests.</summary>
    internal sealed class TestRandom : IRandom
    {
        private uint _state;

        public TestRandom(uint seed)
        {
            _state = (seed * 2654435761u) ^ 0x9E3779B9u;
            if (_state == 0)
            {
                _state = 1;
            }
        }

        public uint NextUInt()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return _state;
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            return minInclusive + (int)(NextUInt() % (uint)(maxExclusive - minInclusive));
        }

        public float NextFloat()
        {
            return (NextUInt() >> 8) / 16777216f;
        }
    }
}
