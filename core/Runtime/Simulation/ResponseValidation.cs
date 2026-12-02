using System.Collections.Generic;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Contrôle des réponses « réussies » du backend avant usage (ADR 0006, conséquences). Fonctions
    /// pures : elles ne lèvent pas et ne modifient rien. Une rencontre refusée est traitée comme une
    /// erreur du backend ; une récompense refusée est ignorée.
    /// </summary>
    internal static class ResponseValidation
    {
        /// <summary>Vrai si la rencontre peut être jouée : identifiant non vide, au moins un robot,
        /// aucun élément <c>null</c>, types de robots, d'objets et d'armes dans leur énumération.</summary>
        public static bool IsWellFormed(Encounter? encounter)
        {
            if (encounter == null || string.IsNullOrEmpty(encounter.EncounterId))
            {
                return false;
            }

            IReadOnlyList<EncounterRobot>? robots = encounter.Robots;
            IReadOnlyList<EncounterPickup>? pickups = encounter.Pickups;
            if (robots == null || robots.Count == 0 || pickups == null)
            {
                return false;
            }

            for (int i = 0; i < robots.Count; i++)
            {
                EncounterRobot? robot = robots[i];
                if (robot == null || robot.Type < RobotType.Scout || robot.Type > RobotType.Marksman)
                {
                    return false;
                }
            }

            for (int i = 0; i < pickups.Count; i++)
            {
                EncounterPickup? pickup = pickups[i];
                if (pickup == null || pickup.Type < PickupType.Medkit || pickup.Type > PickupType.WeaponCrate
                    || (pickup.Weapon is WeaponId weapon && (weapon < WeaponId.Pistol || weapon > WeaponId.SniperRifle)))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Plus grand entier qu'un nombre JSON représente exactement (2^53 - 1). Borne technique,
        /// pas un réglage : aucun total d'expérience ni score de série réel n'en approche, et toute
        /// somme de deux valeurs bornées ainsi tient dans un <c>long</c>.</summary>
        internal const long MaxExactTotal = (1L << 53) - 1;

        /// <summary>Précision des taux (dix-millièmes), la même que <c>StreakScore</c>.</summary>
        private const float RateTolerance = 1e-4f;

        /// <summary>Vrai si la récompense est vraisemblable : points, expérience et score de série
        /// positifs ou nuls et au plus <see cref="MaxExactTotal"/>, points de la rencontre compris dans
        /// le score de série, niveau entre 1 et <paramref name="maxLevel"/>, multiplicateur entre 1 et
        /// <paramref name="maxMultiplier"/>, liste des déblocages présente et faite d'armes connues.</summary>
        /// <param name="reward">Récompense rendue par le backend.</param>
        /// <param name="maxLevel">Niveau maximal (<c>balance/progression.json</c>).</param>
        /// <param name="maxMultiplier">Multiplicateur maximal de série (<c>balance/player.json</c>).</param>
        public static bool IsWellFormed(EncounterReward? reward, int maxLevel, float maxMultiplier)
        {
            if (reward == null
                || reward.Points < 0
                || reward.XpTotal < 0
                || reward.XpTotal > MaxExactTotal
                || reward.StreakScore < reward.Points
                || reward.StreakScore > MaxExactTotal
                || reward.Level < 1
                || reward.Level > maxLevel
                || !float.IsFinite(reward.Multiplier)
                || reward.Multiplier < 1f - RateTolerance
                || reward.Multiplier > maxMultiplier + RateTolerance
                || reward.Unlocked == null)
            {
                return false;
            }

            IReadOnlyList<WeaponId> unlocked = reward.Unlocked;
            for (int i = 0; i < unlocked.Count; i++)
            {
                if (unlocked[i] < WeaponId.Pistol || unlocked[i] > WeaponId.SniperRifle)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
