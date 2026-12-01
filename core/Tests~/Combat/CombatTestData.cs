using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Xunit;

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

        /// <summary>
        /// Avance pas à pas avec la même entrée jusqu'à ce que <paramref name="done"/> soit vrai, et
        /// rend le nombre de tirs partis. Échoue après <paramref name="maxTicks"/> pas : une
        /// régression ne doit jamais faire tourner la suite sans fin.
        /// </summary>
        internal static int RunUntil(PlayerArsenal arsenal, WeaponInput input, Func<bool> done, int maxTicks = 600)
        {
            int shots = 0;
            for (int i = 0; i < maxTicks; i++)
            {
                if (done())
                {
                    return shots;
                }

                shots += arsenal.Tick(TickSeconds, input) ? 1 : 0;
            }

            Assert.True(done(), $"condition toujours fausse après {maxTicks} pas");
            return shots;
        }
    }

    /// <summary>Géométrie vide qui compte les lancers de rayon reçus.</summary>
    internal sealed class CountingGeometry : IWorldGeometry
    {
        public int Raycasts { get; private set; }

        public float PlayableArea => 0f;

        public float DetectedFloorArea => 0f;

        public float NavCellSize => 0.2f;

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            Raycasts++;
            hit = default;
            return false;
        }

        public bool IsLineClear(Vector3 a, Vector3 b) => true;

        public bool IsOccupied(Vector3 position) => false;

        public bool IsWalkable(Vector3 position) => true;

        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results) => 0;

        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => 0;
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
