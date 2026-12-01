using System.IO;
using System.Text.RegularExpressions;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;

namespace Game.Core.Tests.Combat
{
    /// <summary>Configuration réelle de <c>balance/</c> et hasard reproductible pour les tests de Combat.</summary>
    internal static class CombatTestData
    {
        internal const float TickSeconds = 1f / 30f;

        internal static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        /// <summary>
        /// Vraie configuration, sauf la taille des chargeurs : sert à mesurer la cadence sur une
        /// durée plus longue qu'un chargeur.
        /// </summary>
        internal static BalanceConfig WithMagazines(int magazine)
        {
            return BalanceLoader.Load(file =>
            {
                string json = File.ReadAllText(Path.Combine(BalanceSpecTests.BalanceDirectory, file));
                return file == BalanceLoader.WeaponsFile
                    ? Regex.Replace(json, "\"magazine\": \\d+", $"\"magazine\": {magazine}")
                    : json;
            });
        }

        /// <summary>Arsenal de niveau 8 (tout débloqué), <paramref name="id"/> équipée et prête à tirer.</summary>
        internal static PlayerArsenal Equipped(WeaponsConfig weapons, WeaponId id)
        {
            var arsenal = new PlayerArsenal(weapons, 8);
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: id));
            Run(arsenal, 15, default);
            return arsenal;
        }

        /// <summary>Avance de <paramref name="ticks"/> pas avec la même entrée ; rend le nombre de tirs partis.</summary>
        internal static int Run(PlayerArsenal arsenal, int ticks, WeaponInput input, float dt = TickSeconds)
        {
            int shots = 0;
            for (int i = 0; i < ticks; i++)
            {
                shots += arsenal.Tick(dt, input) ? 1 : 0;
            }

            return shots;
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
