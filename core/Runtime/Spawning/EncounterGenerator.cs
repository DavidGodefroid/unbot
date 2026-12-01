using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Spawning
{
    /// <summary>
    /// Génère une rencontre complète : caisse d'arme éventuelle, puis groupe de robots.
    /// Sert hors connexion (section 5, « Solo ») ; le serveur suit le même ordre de tirages.
    /// </summary>
    public static class EncounterGenerator
    {
        /// <summary>
        /// Caisse d'arme du groupe (annexe A, « Objets ») : arme prêtée, ou <c>null</c> sans caisse.
        /// Un <see cref="IRandom.NextFloat"/> est toujours tiré, quel que soit le niveau ; s'il donne
        /// une caisse, un <see cref="IRandom.NextInt"/> choisit parmi les armes prêtables non
        /// débloquées, dans l'ordre de <see cref="WeaponId"/>. Toutes débloquées : pas de caisse.
        /// </summary>
        public static WeaponId? RollWeaponCrate(BalanceConfig config, int playerLevel, IReadOnlyList<WeaponId> unlockedWeapons, IRandom random)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _ = unlockedWeapons ?? throw new ArgumentNullException(nameof(unlockedWeapons));
            _ = random ?? throw new ArgumentNullException(nameof(random));

            PickupsConfig pickups = config.Pickups;
            float draw = random.NextFloat();
            if (playerLevel < pickups.WeaponCrateMinPlayerLevel || draw >= pickups.WeaponCrateChancePerGroup)
            {
                return null;
            }

            var loanable = new List<WeaponId>();
            foreach (WeaponConfig weapon in config.Weapons.All)
            {
                if (pickups.WeaponCrateLoanAmmo.ContainsKey(weapon.Id) && !Contains(unlockedWeapons, weapon.Id))
                {
                    loanable.Add(weapon.Id);
                }
            }

            return loanable.Count == 0 ? (WeaponId?)null : loanable[random.NextInt(0, loanable.Count)];
        }

        /// <summary>Rencontre générée localement : identifiant vide, jamais expirée, vague = groupes détruits + 1.</summary>
        /// <remarks>En escouade, <paramref name="playerLevel"/> et <paramref name="unlockedWeapons"/> sont ceux
        /// de l'hôte : c'est son niveau qui fixe le budget et les types de robots autorisés.</remarks>
        /// <param name="config">Réglages.</param>
        /// <param name="seed">Graine avec laquelle l'appelant a initialisé <paramref name="random"/>, inférieure à 2^63.</param>
        /// <param name="playableAreaSquareMeters">Surface jouable mesurée.</param>
        /// <param name="threatLevel">Menace de la cellule (valeur par défaut sans localisation hors connexion).</param>
        /// <param name="playerLevel">Niveau du joueur.</param>
        /// <param name="groupsDestroyedInStreak">Groupes détruits dans la série.</param>
        /// <param name="playerCount">Joueurs de l'instance.</param>
        /// <param name="unlockedWeapons">Armes débloquées du joueur.</param>
        /// <param name="random">Hasard de la rencontre.</param>
        public static Encounter Generate(
            BalanceConfig config,
            ulong seed,
            float playableAreaSquareMeters,
            int threatLevel,
            int playerLevel,
            int groupsDestroyedInStreak,
            int playerCount,
            IReadOnlyList<WeaponId> unlockedWeapons,
            IRandom random)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));

            AreaTierConfig tier = SpawnBudget.TierFor(config.Spawn, playableAreaSquareMeters);
            int budget = SpawnBudget.Compute(config.Spawn, tier.BaseBudget, threatLevel, playerLevel, groupsDestroyedInStreak, playerCount);
            WeaponId? crate = RollWeaponCrate(config, playerLevel, unlockedWeapons, random);

            var robots = new List<EncounterRobot>();
            bool guarded = GroupComposer.Compose(config, tier, budget, playerLevel, threatLevel, crate.HasValue, random, robots);
            var pickups = new List<EncounterPickup>();
            if (crate.HasValue && guarded)
            {
                pickups.Add(new EncounterPickup { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = crate });
            }

            return new Encounter
            {
                Seed = seed,
                ThreatLevel = threatLevel,
                Wave = groupsDestroyedInStreak + 1,
                Robots = robots,
                Pickups = pickups,
                ExpiresAt = DateTimeOffset.MaxValue,
            };
        }

        /// <summary>Délai avant le groupe suivant, tiré uniformément dans l'intervalle de la
        /// configuration (20 à 40 s) par un <see cref="IRandom.NextFloat"/>.</summary>
        public static float DrawNextGroupDelaySeconds(SpawnConfig spawn, IRandom random)
        {
            _ = spawn ?? throw new ArgumentNullException(nameof(spawn));
            _ = random ?? throw new ArgumentNullException(nameof(random));

            FloatRange delay = spawn.NextGroupDelaySeconds;
            return delay.Min + (random.NextFloat() * (delay.Max - delay.Min));
        }

        private static bool Contains(IReadOnlyList<WeaponId> weapons, WeaponId id)
        {
            for (int i = 0; i < weapons.Count; i++)
            {
                if (weapons[i] == id)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
