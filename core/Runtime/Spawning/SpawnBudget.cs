using System;
using Game.Core.Balance;

namespace Game.Core.Spawning
{
    /// <summary>
    /// Budget d'apparition d'un groupe (annexe A, « Budget d'apparition »). Fonctions pures,
    /// réimplémentées en Go par le serveur : les deux doivent rendre le même entier.
    /// </summary>
    /// <remarks>
    /// Règle de calcul à reproduire à l'identique côté serveur :
    /// <list type="bullet">
    /// <item>tout est calculé en <c>double</c> IEEE 754 (<c>float64</c> en Go) ;</item>
    /// <item>les coefficients sont les décimaux de <c>balance/spawn.json</c> lus en double
    /// (0,15 est le double le plus proche de 0,15, pas un <c>float</c> élargi) ;</item>
    /// <item>chaque facteur vaut <c>1 + coefficient × n</c>, la multiplication d'abord, puis l'addition,
    /// sans opération fusionnée (en Go, écrire <c>1 + float64(k*n)</c> : sans la conversion explicite,
    /// le compilateur peut émettre un FMA sur arm64 et changer le dernier bit) ;</item>
    /// <item>le produit se fait de gauche à droite dans l'ordre de la formule :
    /// base, menace, niveau, groupes détruits, joueurs ;</item>
    /// <item>le résultat est arrondi à l'entier inférieur.</item>
    /// </list>
    /// Conséquence assumée : quand le produit exact est un entier, le double peut tomber juste
    /// en dessous. Avec les valeurs actuelles, c'est le cas de deux combinaisons (base 10, menace 1,
    /// 4 joueurs, niveau 5 et 8 groupes, ou niveau 10 et 5 groupes) : 62 au lieu de 63.
    /// </remarks>
    public static class SpawnBudget
    {
        /// <summary>Palier de surface (ADR 0001, point 11) : strictement sous la borne pour le
        /// premier palier, borne comprise pour les suivants, le dernier est sans limite.</summary>
        public static AreaTierConfig TierFor(SpawnConfig spawn, float playableAreaSquareMeters)
        {
            if (spawn == null)
            {
                throw new ArgumentNullException(nameof(spawn));
            }

            int last = spawn.AreaTiers.Count - 1;
            for (int i = 0; i < last; i++)
            {
                float? max = spawn.AreaTiers[i].MaxAreaSquareMeters;
                if (!max.HasValue)
                {
                    return spawn.AreaTiers[i];
                }

                bool inside = i == 0 ? playableAreaSquareMeters < max.Value : playableAreaSquareMeters <= max.Value;
                if (inside)
                {
                    return spawn.AreaTiers[i];
                }
            }

            return spawn.AreaTiers[last];
        }

        /// <summary>Budget du groupe pour une surface jouable donnée.</summary>
        public static int Compute(
            SpawnConfig spawn, float playableAreaSquareMeters, int threatLevel, int playerLevel, int groupsDestroyedInStreak, int playerCount)
        {
            int baseBudget = TierFor(spawn, playableAreaSquareMeters).BaseBudget;
            return Compute(spawn, baseBudget, threatLevel, playerLevel, groupsDestroyedInStreak, playerCount);
        }

        /// <summary>Budget du groupe à partir du budget de base d'un palier.</summary>
        /// <param name="spawn">Réglages d'apparition.</param>
        /// <param name="baseBudget">Budget de base du palier.</param>
        /// <param name="threatLevel">Menace de la cellule, 1 au moins.</param>
        /// <param name="playerLevel">Niveau du joueur, plafonné par la configuration (20).</param>
        /// <param name="groupsDestroyedInStreak">Groupes détruits dans la série, plafonnés (10) :
        /// c'est ce qui rend le groupe suivant « un peu plus fort ».</param>
        /// <param name="playerCount">Joueurs de l'instance, 1 en solo.</param>
        public static int Compute(
            SpawnConfig spawn, int baseBudget, int threatLevel, int playerLevel, int groupsDestroyedInStreak, int playerCount)
        {
            if (spawn == null)
            {
                throw new ArgumentNullException(nameof(spawn));
            }

            if (threatLevel < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(threatLevel), threatLevel, "La menace vaut 1 au moins.");
            }

            if (playerLevel < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(playerLevel), playerLevel, "Niveau négatif.");
            }

            if (groupsDestroyedInStreak < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(groupsDestroyedInStreak), groupsDestroyedInStreak, "Compteur négatif.");
            }

            if (playerCount < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(playerCount), playerCount, "Il y a au moins un joueur.");
            }

            double budget = baseBudget;
            budget *= Factor(spawn.BudgetPerThreatLevel, threatLevel - 1);
            budget *= Factor(spawn.BudgetPerPlayerLevel, Math.Min(playerLevel, spawn.BudgetPlayerLevelCap));
            budget *= Factor(spawn.BudgetPerGroupInStreak, Math.Min(groupsDestroyedInStreak, spawn.BudgetGroupsInStreakCap));
            budget *= Factor(spawn.BudgetPerExtraPlayer, playerCount - 1);
            return (int)Math.Floor(budget);
        }

        private static double Factor(float coefficient, int count)
        {
            // La configuration expose des float. Le passage par decimal (7 chiffres significatifs)
            // redonne le décimal écrit dans le JSON, donc le même double que le serveur.
            double exact = (double)(decimal)coefficient;
            double product = exact * count;
            return 1.0 + product;
        }
    }
}
