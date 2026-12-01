using System;
using System.IO;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Tests.Combat
{
    /// <summary>Configuration réelle de <c>balance/</c> et hasard reproductible pour les tests de Combat.</summary>
    internal static class CombatTestData
    {
        internal const float TickSeconds = 1f / 30f;

        internal static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        /// <summary>Vraie configuration, avec un remplacement de texte dans <c>weapons.json</c>.</summary>
        internal static BalanceConfig WithWeaponsEdit(string oldText, string newText)
        {
            return BalanceLoader.Load(file =>
            {
                string json = File.ReadAllText(Path.Combine(BalanceSpecTests.BalanceDirectory, file));
                if (file != BalanceLoader.WeaponsFile)
                {
                    return json;
                }

                if (!json.Contains(oldText, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"« {oldText} » absent de {file}.");
                }

                return json.Replace(oldText, newText, StringComparison.Ordinal);
            });
        }
    }

    /// <summary>Générateur xorshift32 : même graine, même suite.</summary>
    internal sealed class TestRandom : IRandom
    {
        private uint _state;

        internal TestRandom(uint seed)
        {
            _state = seed == 0 ? 1u : seed;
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
            return (NextUInt() >> 8) * (1f / 16777216f);
        }
    }
}
