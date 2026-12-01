using System;
using Game.Core.Balance;
using Game.Core.Spawning;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Annexe A, « Budget d'apparition », et ADR 0001 point 11. Valeurs de la spec en clair.</summary>
    public class SpawnBudgetTests
    {
        private static readonly SpawnConfig Spawn = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).Spawn;

        [Theory]
        [InlineData(0f, 3, 2, 3)]
        [InlineData(19.9f, 3, 2, 3)]
        [InlineData(20f, 6, 4, 6)]
        [InlineData(100f, 6, 4, 6)]
        [InlineData(100.1f, 10, 6, 12)]
        [InlineData(5000f, 10, 6, 12)]
        public void Area_tiers(float area, int baseBudget, int minRobots, int maxRobots)
        {
            AreaTierConfig tier = SpawnBudget.TierFor(Spawn, area);

            Assert.Equal(baseBudget, tier.BaseBudget);
            Assert.Equal(minRobots, tier.MinRobots);
            Assert.Equal(maxRobots, tier.MaxRobots);
        }

        /// <summary>
        /// Table de vecteurs à reprendre telle quelle par le serveur Go (arithmétique décimale exacte) :
        /// base, menace, niveau, groupes détruits dans la série, joueurs → budget.
        /// </summary>
        [Theory]
        // Aucun facteur.
        [InlineData(3, 1, 0, 0, 1, 3)]
        [InlineData(6, 1, 0, 0, 1, 6)]
        [InlineData(10, 1, 0, 0, 1, 10)]
        // Menace seule : +15 % par niveau au-dessus de 1.
        [InlineData(6, 2, 0, 0, 1, 6)] // 6,9
        [InlineData(6, 3, 0, 0, 1, 7)] // 7,8
        [InlineData(6, 5, 0, 0, 1, 9)] // 9,6
        // Niveau seul : +5 % par niveau, plafonné à 20.
        [InlineData(6, 1, 1, 0, 1, 6)] // 6,3
        [InlineData(6, 1, 3, 0, 1, 6)] // 6,9
        [InlineData(10, 1, 4, 0, 1, 12)] // 12 juste
        [InlineData(6, 1, 20, 0, 1, 12)] // 12 juste
        [InlineData(6, 1, 21, 0, 1, 12)]
        [InlineData(6, 1, 30, 0, 1, 12)]
        // Groupes détruits seuls : +10 % par groupe, plafonné à 10.
        [InlineData(6, 1, 0, 3, 1, 7)] // 7,8
        [InlineData(6, 1, 0, 10, 1, 12)] // 12 juste
        [InlineData(6, 1, 0, 11, 1, 12)]
        [InlineData(6, 1, 0, 12, 1, 12)]
        // Joueurs seuls : +60 % par joueur en plus.
        [InlineData(6, 1, 0, 0, 2, 9)] // 9,6
        [InlineData(6, 1, 0, 0, 3, 13)] // 13,2
        [InlineData(6, 1, 0, 0, 4, 16)] // 16,8
        [InlineData(10, 1, 0, 0, 2, 16)] // 16 juste
        // Facteurs combinés.
        [InlineData(3, 1, 1, 0, 1, 3)] // 3,15
        [InlineData(10, 1, 1, 0, 1, 10)] // 10,5
        [InlineData(10, 2, 1, 0, 1, 12)] // 12,075
        [InlineData(3, 2, 5, 1, 1, 4)] // 4,74375
        [InlineData(6, 3, 1, 0, 1, 8)] // 8,19
        [InlineData(6, 2, 12, 3, 3, 31)] // 31,5744
        [InlineData(10, 3, 7, 4, 2, 39)] // 39,312
        [InlineData(3, 5, 20, 10, 1, 19)] // 19,2
        [InlineData(10, 5, 20, 10, 4, 179)] // 179,2 : maximum
        [InlineData(10, 5, 30, 12, 4, 179)]
        // Produit exact entier : 63 (un calcul en double donnerait 62,99999999999999, donc 62).
        [InlineData(10, 1, 5, 8, 4, 63)]
        [InlineData(10, 1, 10, 5, 4, 63)]
        // Juste sous un entier, et juste dessus.
        [InlineData(3, 1, 13, 0, 1, 4)] // 4,95
        [InlineData(10, 2, 20, 10, 2, 73)] // 73,6
        [InlineData(6, 4, 20, 5, 4, 73)] // 73,08
        public void Budget_vectors(int baseBudget, int threat, int level, int groups, int players, int expected)
        {
            Assert.Equal(expected, SpawnBudget.Compute(Spawn, baseBudget, threat, level, groups, players));
        }

        [Fact]
        public void Budget_from_area_uses_the_tier_base()
        {
            Assert.Equal(3, SpawnBudget.Compute(Spawn, 19.9f, 1, 1, 0, 1));
            Assert.Equal(8, SpawnBudget.Compute(Spawn, 34.5f, 3, 1, 0, 1));
            Assert.Equal(179, SpawnBudget.Compute(Spawn, 100.1f, 5, 20, 10, 4));
        }

        [Fact]
        public void Next_group_is_stronger_with_each_group_destroyed_in_the_streak()
        {
            int previous = SpawnBudget.Compute(Spawn, 10, 1, 1, 0, 1);
            for (int groups = 1; groups <= 10; groups++)
            {
                int budget = SpawnBudget.Compute(Spawn, 10, 1, 1, groups, 1);
                Assert.True(budget > previous, $"groupes = {groups}");
                previous = budget;
            }
        }

        [Fact]
        public void Invalid_inputs_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => SpawnBudget.TierFor(null!, 10f));
            Assert.Throws<ArgumentNullException>(() => SpawnBudget.Compute(null!, 6, 1, 1, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SpawnBudget.Compute(Spawn, 6, 0, 1, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SpawnBudget.Compute(Spawn, 6, 1, -1, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SpawnBudget.Compute(Spawn, 6, 1, 1, -1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SpawnBudget.Compute(Spawn, 6, 1, 1, 0, 0));
        }
    }
}
