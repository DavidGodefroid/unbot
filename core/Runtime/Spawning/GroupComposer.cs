using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Spawning
{
    /// <summary>
    /// Compose un groupe de robots (annexe A, « Budget d'apparition »). Le serveur compose
    /// avec la même fonction (annexe D) : mêmes tirages, dans le même ordre.
    /// </summary>
    /// <remarks>
    /// Ordre des tirages, un <see cref="IRandom.NextInt"/> sur le nombre de candidats par robot,
    /// même quand il n'y a qu'un candidat ; les candidats sont dans l'ordre de <see cref="RobotType"/> :
    /// <list type="number">
    /// <item>les gardes d'une caisse d'arme, sans tirage ;</item>
    /// <item>si aucun robot garanti (Éclaireur ou Soldat) n'est déjà là, un tirage parmi les types garantis ;</item>
    /// <item>un tirage par robot tant que le budget et le plafond du palier le permettent.</item>
    /// </list>
    /// Minimum du palier : un type n'est candidat que si le budget restant après lui paie encore
    /// les robots manquants au coût le moins cher. Si aucun type ne le permet, le budget prime :
    /// tout type payable est candidat et le groupe peut compter moins de robots que le minimum.
    /// </remarks>
    public static class GroupComposer
    {
        /// <summary>Niveau minimal du joueur, ou menace suffisante pour les types qui ont cette dérogation.</summary>
        public static bool IsAllowed(RobotConfig robot, int playerLevel, int threatLevel)
        {
            if (robot == null)
            {
                throw new ArgumentNullException(nameof(robot));
            }

            return playerLevel >= robot.MinPlayerLevel
                || (robot.MinThreatOverride.HasValue && threatLevel >= robot.MinThreatOverride.Value);
        }

        /// <summary>Ajoute le groupe à <paramref name="results"/>, identifiants 1 à n.</summary>
        /// <param name="config">Réglages.</param>
        /// <param name="tier">Palier de surface : minimum et plafond de robots.</param>
        /// <param name="budget">Budget de <see cref="SpawnBudget"/>.</param>
        /// <param name="playerLevel">Niveau du joueur (de l'hôte en escouade), 1 au moins.</param>
        /// <param name="threatLevel">Menace de la cellule.</param>
        /// <param name="guardWeaponCrate">Vrai si le groupe garde une caisse d'arme.</param>
        /// <param name="random">Hasard de la rencontre.</param>
        /// <param name="results">Liste vide qui reçoit le groupe.</param>
        /// <returns>Faux si la garde était demandée et que le budget ou le plafond ne la permet pas :
        /// le groupe est alors composé sans garde et l'appelant retire la caisse.</returns>
        public static bool Compose(
            BalanceConfig config,
            AreaTierConfig tier,
            int budget,
            int playerLevel,
            int threatLevel,
            bool guardWeaponCrate,
            IRandom random,
            IList<EncounterRobot> results)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _ = tier ?? throw new ArgumentNullException(nameof(tier));
            _ = random ?? throw new ArgumentNullException(nameof(random));
            _ = results ?? throw new ArgumentNullException(nameof(results));
            if (playerLevel < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(playerLevel), playerLevel, "Le niveau d'un joueur commence à 1.");
            }

            var state = new State(config, tier, budget, playerLevel, threatLevel, results);
            bool guarded = true;
            if (guardWeaponCrate)
            {
                RobotConfig guard = config.Robots[config.Pickups.WeaponCrateGuardType];
                int guards = config.Pickups.WeaponCrateMinGuards;
                guarded = guards <= tier.MaxRobots && guards * guard.SpawnCost <= budget;
                for (int i = 0; guarded && i < guards; i++)
                {
                    state.Add(guard);
                }
            }

            if (!state.HasGuaranteed && state.Collect(guaranteedOnly: true) > 0)
            {
                state.AddRandom(random);
            }

            while (state.Collect(guaranteedOnly: false) > 0)
            {
                state.AddRandom(random);
            }

            return guarded;
        }

        private sealed class State
        {
            private readonly IReadOnlyList<RobotType> _guaranteed;
            private readonly AreaTierConfig _tier;
            private readonly IList<EncounterRobot> _results;
            private readonly List<RobotConfig> _allowed = new List<RobotConfig>();
            private readonly List<RobotConfig> _candidates = new List<RobotConfig>();
            private readonly int _cheapest = int.MaxValue;
            private int _remaining;

            public State(BalanceConfig config, AreaTierConfig tier, int budget, int playerLevel, int threatLevel, IList<EncounterRobot> results)
            {
                _guaranteed = config.Spawn.GuaranteedTypes;
                _tier = tier;
                _results = results;
                _remaining = budget;
                foreach (RobotConfig robot in config.Robots.All)
                {
                    if (IsAllowed(robot, playerLevel, threatLevel))
                    {
                        _allowed.Add(robot);
                        _cheapest = Math.Min(_cheapest, robot.SpawnCost);
                    }
                }
            }

            public bool HasGuaranteed { get; private set; }

            public void Add(RobotConfig robot)
            {
                _remaining -= robot.SpawnCost;
                HasGuaranteed |= IsGuaranteed(robot.Type);
                _results.Add(new EncounterRobot { RobotId = (uint)(_results.Count + 1), Type = robot.Type });
            }

            public void AddRandom(IRandom random)
            {
                Add(_candidates[random.NextInt(0, _candidates.Count)]);
            }

            /// <summary>Remplit les candidats : d'abord ceux qui laissent atteindre le minimum, sinon tout type payable.</summary>
            public int Collect(bool guaranteedOnly)
            {
                _candidates.Clear();
                if (_results.Count >= _tier.MaxRobots)
                {
                    return 0;
                }

                long reserve = (long)Math.Max(0, _tier.MinRobots - _results.Count - 1) * _cheapest;
                for (int pass = 0; pass < 2 && _candidates.Count == 0; pass++)
                {
                    foreach (RobotConfig robot in _allowed)
                    {
                        bool affordable = robot.SpawnCost <= _remaining && (pass == 1 || _remaining - robot.SpawnCost >= reserve);
                        if (affordable && (!guaranteedOnly || IsGuaranteed(robot.Type)))
                        {
                            _candidates.Add(robot);
                        }
                    }
                }

                return _candidates.Count;
            }

            private bool IsGuaranteed(RobotType type)
            {
                for (int i = 0; i < _guaranteed.Count; i++)
                {
                    if (_guaranteed[i] == type)
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }
}
