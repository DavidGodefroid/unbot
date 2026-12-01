using System;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Player;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Expérience et niveau du joueur, réconciliés avec le serveur (docs/spec.md, section 5, « Solo »).
    /// </summary>
    /// <remarks>
    /// <para>Le serveur fait foi : <see cref="ServerXp"/> est le dernier total qu'il a rendu (ou celui
    /// du profil au départ). Pendant une rencontre créditée, chaque robot détruit ajoute une
    /// prédiction (<see cref="PendingXp"/>) pour que le niveau et les déblocages s'affichent sans
    /// attendre ; le total exposé vaut <c>ServerXp + PendingXp</c>.</para>
    /// <para>À la réponse du serveur, la prédiction de cette rencontre est retirée et remplacée par
    /// le total du serveur ; en cas de refus elle est retirée sans rien à la place. Le niveau est
    /// celui que rend le serveur quand plus rien n'est en attente ; sinon le plus haut entre le
    /// sien et celui que donne le total prédit. Une rencontre hors connexion n'entre jamais ici.</para>
    /// </remarks>
    internal sealed class ProgressionLedger
    {
        private readonly ProgressionConfig _config;
        private readonly WeaponsConfig _weapons;
        private Progression _progression;

        public ProgressionLedger(ProgressionConfig config, WeaponsConfig weapons, long totalXp)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
            _progression = new Progression(config, weapons, totalXp);
            ServerXp = totalXp;
            Level = _progression.Level;
        }

        public int Level { get; private set; }

        /// <summary>Dernier total d'expérience confirmé par le serveur.</summary>
        public long ServerXp { get; private set; }

        /// <summary>Expérience prédite pour les rencontres dont le serveur n'a pas encore répondu.</summary>
        public long PendingXp { get; private set; }

        public long TotalXp => _progression.TotalXp;

        /// <summary>Total à atteindre pour le niveau suivant, <c>null</c> au niveau maximal.</summary>
        public long? XpNextLevel => _progression.XpNextLevel;

        /// <summary>Prédit l'expérience de points marqués dans une rencontre créditée.</summary>
        /// <returns>Expérience prédite, à rendre à <see cref="Confirm"/> ou <see cref="Reject"/>.</returns>
        public long AddPredicted(int points)
        {
            long gained = _progression.AddPoints(points);
            PendingXp += gained;
            Level = Math.Max(Level, _progression.Level);
            return gained;
        }

        /// <summary>Le serveur a crédité une rencontre dont <paramref name="predictedXp"/> avait été prédit.</summary>
        public void Confirm(long predictedXp, EncounterReward reward)
        {
            _ = reward ?? throw new ArgumentNullException(nameof(reward));
            PendingXp = Math.Max(0, PendingXp - predictedXp);
            ServerXp = Math.Max(0, reward.XpTotal);
            Rebuild();
            int serverLevel = Math.Clamp(reward.Level, 1, _config.MaxLevel);
            Level = PendingXp == 0 ? serverLevel : Math.Max(serverLevel, _progression.Level);
        }

        /// <summary>Le serveur a refusé une rencontre, ou n'a pas pu la recevoir : sa prédiction est retirée.</summary>
        public void Reject(long predictedXp)
        {
            PendingXp = Math.Max(0, PendingXp - predictedXp);
            Rebuild();
            Level = _progression.Level;
        }

        private void Rebuild()
        {
            long total = ServerXp > long.MaxValue - PendingXp ? long.MaxValue : ServerXp + PendingXp;
            if (total != _progression.TotalXp)
            {
                _progression = new Progression(_config, _weapons, total);
            }
        }
    }
}
