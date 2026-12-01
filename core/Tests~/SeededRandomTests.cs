using System;
using System.Linq;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests
{
    public class SeededRandomTests
    {
        private static uint[] Take(SeededRandom random, int count)
        {
            return Enumerable.Range(0, count).Select(_ => random.NextUInt()).ToArray();
        }

        [Fact]
        public void Matches_the_PCG32_reference_vector()
        {
            // Sortie de pcg32-demo (pcg-c-basic) pour pcg32_srandom_r(&rng, 42u, 54u).
            uint[] expected = { 0xa15c02b7, 0x7b47f409, 0xba1d3330, 0x83d2f293, 0xbfa4784b, 0xcbed606e };

            Assert.Equal(expected, Take(new SeededRandom(42UL, 54UL), 6));
        }

        [Fact]
        public void Same_seed_gives_the_same_frozen_sequence()
        {
            // Valeurs figées : un changement ici casserait la reproductibilité des rencontres.
            uint[] expected = { 2022800520u, 166774914u, 1284835710u, 4000574169u };

            Assert.Equal(expected, Take(new SeededRandom(1234567890123UL), 4));
            Assert.Equal(expected, Take(new SeededRandom(1234567890123UL), 4));
        }

        [Fact]
        public void Different_seeds_or_streams_give_different_sequences()
        {
            uint[] reference = Take(new SeededRandom(1UL), 8);

            Assert.NotEqual(reference, Take(new SeededRandom(2UL), 8));
            Assert.NotEqual(reference, Take(new SeededRandom(1UL, 7UL), 8));
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(-3, 4)]
        [InlineData(5, 12)]
        public void NextInt_stays_in_bounds(int min, int max)
        {
            var random = new SeededRandom(99UL);
            for (int n = 0; n < 2000; n++)
            {
                Assert.InRange(random.NextInt(min, max), min, max - 1);
            }
        }

        [Fact]
        public void NextInt_spreads_over_the_full_int_range()
        {
            var random = new SeededRandom(11UL);
            int[] quartiles = new int[4];
            for (int n = 0; n < 4000; n++)
            {
                int value = random.NextInt(int.MinValue, int.MaxValue);
                Assert.NotEqual(int.MaxValue, value);
                quartiles[(int)(((long)value - int.MinValue) >> 30)]++;
            }

            Assert.All(quartiles, c => Assert.InRange(c, 850, 1150));
        }

        [Fact]
        public void NextInt_reaches_every_value_and_rejects_empty_ranges()
        {
            var random = new SeededRandom(7UL);
            int[] counts = new int[6];
            for (int n = 0; n < 6000; n++)
            {
                counts[random.NextInt(0, 6)]++;
            }

            Assert.All(counts, c => Assert.InRange(c, 850, 1150));
            Assert.Throws<ArgumentOutOfRangeException>(() => random.NextInt(3, 3));
        }

        [Fact]
        public void NextFloat_is_in_zero_one_and_roughly_uniform()
        {
            var random = new SeededRandom(3UL);
            double sum = 0d;
            for (int n = 0; n < 10000; n++)
            {
                float value = random.NextFloat();
                Assert.True(value >= 0f && value < 1f);
                sum += value;
            }

            Assert.InRange(sum / 10000d, 0.48, 0.52);
        }
    }
}
