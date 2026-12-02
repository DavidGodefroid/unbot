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

        /// <summary>Vrai si la récompense est vraisemblable : points, expérience et score de série
        /// positifs ou nuls, niveau entre 1 et <paramref name="maxLevel"/>, multiplicateur fini et
        /// strictement positif, liste des déblocages présente.</summary>
        public static bool IsWellFormed(EncounterReward? reward, int maxLevel)
        {
            return reward != null
                && reward.Points >= 0
                && reward.XpTotal >= 0
                && reward.StreakScore >= 0
                && reward.Level >= 1
                && reward.Level <= maxLevel
                && float.IsFinite(reward.Multiplier)
                && reward.Multiplier > 0f
                && reward.Unlocked != null;
        }
    }
}
