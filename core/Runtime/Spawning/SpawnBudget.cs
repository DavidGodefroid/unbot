using System;
using Game.Core.Balance;

namespace Game.Core.Spawning
{
    /// <summary>
    /// Budget d'apparition d'un groupe (annexe A, « Budget d'apparition »). Fonctions pures,
    /// réimplémentées en Go par le serveur : les deux doivent rendre le même entier.
    /// </summary>
    /// <remarks>
    /// Règle de calcul à reproduire à l'identique côté serveur : arithmétique décimale EXACTE,
    /// jamais de flottant binaire.
    /// <list type="bullet">
    /// <item>les coefficients sont les décimaux écrits dans <c>balance/spawn.json</c> (0,15 ; 0,05 ; 0,10 ; 0,60) ;</item>
    /// <item>chaque facteur vaut <c>1 + coefficient × n</c> ; le budget est le produit exact de la base
    /// et des quatre facteurs (menace, niveau, groupes détruits, joueurs) ;</item>
    /// <item>le résultat est arrondi à l'entier inférieur.</item>
    /// </list>
    /// Ici le calcul se fait en <c>decimal</c>, exact pour ces grandeurs. En Go : entiers mis à
    /// l'échelle (coefficients en centièmes, produit sur 10^8) ou <c>big.Rat</c>. Un produit qui
    /// tombe juste sur un entier donne cet entier (base 10, menace 1, niveau 5, 8 groupes,
    /// 4 joueurs : 63, là où un calcul en double donnerait 62).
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

            decimal budget = baseBudget;
            budget *= Factor(spawn.BudgetPerThreatLevel, threatLevel - 1);
            budget *= Factor(spawn.BudgetPerPlayerLevel, Math.Min(playerLevel, spawn.BudgetPlayerLevelCap));
            budget *= Factor(spawn.BudgetPerGroupInStreak, Math.Min(groupsDestroyedInStreak, spawn.BudgetGroupsInStreakCap));
            budget *= Factor(spawn.BudgetPerExtraPlayer, playerCount - 1);
            return (int)decimal.Floor(budget);
        }

        private static decimal Factor(float coefficient, int count)
        {
            // La configuration expose des float. La conversion en decimal (7 chiffres significatifs)
            // redonne exactement le décimal écrit dans le JSON.
            return 1m + ((decimal)coefficient * count);
        }
    }
}
