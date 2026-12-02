using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Player
{
    /// <summary>
    /// Assemble vie, série et progression d'un joueur et applique les règles qui les lient
    /// (docs/spec.md, section 2, « Vie, soin, mort ») : à la mort, la série retombe à zéro, son score
    /// est rendu pour enregistrement et les armes prêtées sont perdues ; l'expérience et les armes
    /// débloquées sont conservées. Être mis à terre puis relevé ne coupe pas la série.
    /// </summary>
    public sealed class PlayerCombatState
    {
        /// <param name="config">Réglages de <c>balance/</c>.</param>
        /// <param name="inSquad">Vrai en escouade (à terre et relève), faux en solo.</param>
        /// <param name="totalXp">Expérience totale du profil.</param>
        /// <param name="bestStreakScore">Meilleur score de série du profil.</param>
        public PlayerCombatState(BalanceConfig config, bool inSquad, long totalXp = 0, long bestStreakScore = 0)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            Health = new PlayerHealth(config.Player, inSquad);
            Streak = new StreakScore(config.Player, config.Robots, bestStreakScore);
            Progression = new Progression(config.Progression, config.Weapons, totalXp);
            Health.Changed += OnLifeChanged;
        }

        /// <summary>Mort du joueur : score affiché de la série qui vient de finir (zéro compris). La part
        /// à enregistrer est dans <c>Streak.LastEndedRecordedScore</c>.</summary>
        public event Action<long>? StreakEnded;

        /// <summary>Mort du joueur : les armes prêtées par les caisses sont perdues (annexe A, « Objets »).</summary>
        public event Action? LentWeaponsLost;

        public PlayerHealth Health { get; }

        public StreakScore Streak { get; }

        public Progression Progression { get; }

        /// <summary>
        /// Ce joueur détruit un robot : points de la série, crédités aussi en expérience.
        /// Un joueur à terre, en récupération ou en pause ne marque rien : zéro, sans aucun changement.
        /// </summary>
        /// <param name="type">Type du robot détruit.</param>
        /// <param name="credited">Faux pour une rencontre que le serveur ne créditera pas (groupe généré
        /// hors connexion, section 5) : les points entrent dans le score affiché de la série, mais ni
        /// dans sa part enregistrée ni dans l'expérience.</param>
        /// <returns>Points marqués, à passer à <see cref="TeammateDestroyedRobot"/> chez les coéquipiers.</returns>
        public int RobotDestroyed(RobotType type, bool credited = true)
        {
            if (!Health.CanPlay)
            {
                return 0;
            }

            int points = Streak.RegisterKill(type, credited);
            if (credited)
            {
                Progression.AddPoints(points);
            }

            return points;
        }

        /// <summary>
        /// Un coéquipier détruit un robot : bonus d'assistance, crédité aussi en expérience.
        /// Un joueur à terre, en récupération ou en pause ne reçoit rien : zéro, sans aucun changement.
        /// </summary>
        /// <param name="killPoints">Points marqués par le tireur.</param>
        /// <param name="credited">Faux pour une rencontre que le serveur ne créditera pas.</param>
        /// <returns>Points marqués par ce joueur.</returns>
        public int TeammateDestroyedRobot(int killPoints, bool credited = true)
        {
            if (!Health.CanPlay)
            {
                return 0;
            }

            int points = Streak.RegisterAssist(killPoints, credited);
            if (credited)
            {
                Progression.AddPoints(points);
            }

            return points;
        }

        private void OnLifeChanged(PlayerLifeEvent change)
        {
            if (change != PlayerLifeEvent.Died)
            {
                return;
            }

            // La série est remise à zéro qu'il y ait ou non un abonné.
            long score = Streak.End();
            StreakEnded?.Invoke(score);
            LentWeaponsLost?.Invoke();
        }
    }
}
