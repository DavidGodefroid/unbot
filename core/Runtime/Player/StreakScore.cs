using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Player
{
    /// <summary>
    /// Série et score d'un joueur (docs/spec.md, section 2, « Robots » et « Solo et escouade »).
    /// </summary>
    /// <remarks>
    /// <para>Multiplicateur : <c>min(plafond, 1 + bonus × robots déjà détruits dans la série)</c>. Il est
    /// appliqué avant l'incrément : le premier robot d'une série rapporte ses points ×1,0, le deuxième
    /// ×1,1, car le bonus récompense les robots détruits « sans mourir » avant celui-ci. Avec +10 % et
    /// un plafond de ×3, le plafond est atteint à partir du 21e robot.</para>
    /// <para>Arrondi : tout le calcul est en entiers, au dix-millième près pour les taux, et les points
    /// sont arrondis à l'entier le plus proche, la demie vers le haut (25 × 1,1 = 27,5 donne 28). Le
    /// serveur peut reproduire ce calcul à l'identique, sans virgule flottante.</para>
    /// <para>Assistance : chaque coéquipier reçoit la part d'assistance des points marqués par le tireur,
    /// multiplicateur du tireur compris. Ces points comptent dans le score de sa série mais ne font pas
    /// monter son multiplicateur : seuls ses propres robots détruits le font.</para>
    /// </remarks>
    public sealed class StreakScore
    {
        // Précision des taux (multiplicateur, assistance) : dix-millièmes. Pas un réglage.
        private const long Scale = 10000;

        private readonly RobotsConfig _robots;
        private readonly long _bonusScaled;
        private readonly long _maxScaled;
        private readonly long _assistScaled;

        /// <param name="player">Réglages de <c>balance/player.json</c> (série, assistance).</param>
        /// <param name="robots">Réglages de <c>balance/robots.json</c> (points par robot).</param>
        /// <param name="bestScore">Meilleur score de série déjà connu (profil), zéro par défaut.</param>
        public StreakScore(PlayerConfig player, RobotsConfig robots, long bestScore = 0)
        {
            if (player == null)
            {
                throw new ArgumentNullException(nameof(player));
            }

            if (bestScore < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(bestScore), bestScore, "Score négatif.");
            }

            _robots = robots ?? throw new ArgumentNullException(nameof(robots));
            _bonusScaled = ToScaled(player.StreakBonusPerKill);
            _maxScaled = ToScaled(player.StreakMaxMultiplier);
            _assistScaled = ToScaled(player.AssistBonus);
            BestScore = bestScore;
        }

        /// <summary>Fin d'une série, avec son score à enregistrer (zéro compris).</summary>
        public event Action<long>? Ended;

        /// <summary>Robots détruits par ce joueur depuis le début de la série.</summary>
        public int Kills { get; private set; }

        /// <summary>Score de la série en cours.</summary>
        public long Score { get; private set; }

        /// <summary>Plus haut score atteint en une seule série, série en cours comprise.</summary>
        public long BestScore { get; private set; }

        /// <summary>Multiplicateur appliqué au prochain robot détruit.</summary>
        public float Multiplier => MultiplierScaled / (float)Scale;

        private long MultiplierScaled => Math.Min(_maxScaled, Scale + (_bonusScaled * Kills));

        /// <summary>Ce joueur détruit un robot : ses points, multipliés par la série, puis la série avance.</summary>
        /// <returns>Points marqués.</returns>
        public int RegisterKill(RobotType type)
        {
            int points = RoundedProduct(_robots[type].Points, MultiplierScaled);
            Kills++;
            Add(points);
            return points;
        }

        /// <summary>Bonus d'assistance versé à chaque coéquipier pour des points marqués par le tireur.</summary>
        /// <param name="killPoints">Points rendus par <see cref="RegisterKill"/> chez le tireur.</param>
        public int AssistPoints(int killPoints)
        {
            if (killPoints < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(killPoints), killPoints, "Points négatifs.");
            }

            return RoundedProduct(killPoints, _assistScaled);
        }

        /// <summary>Un coéquipier détruit un robot : ce joueur reçoit le bonus d'assistance.</summary>
        /// <returns>Points marqués.</returns>
        public int RegisterAssist(int killPoints)
        {
            int points = AssistPoints(killPoints);
            Add(points);
            return points;
        }

        /// <summary>Mort du joueur : rend le score de la série pour enregistrement et remet la série à zéro.</summary>
        public long End()
        {
            long score = Score;
            Score = 0;
            Kills = 0;
            Ended?.Invoke(score);
            return score;
        }

        private static long ToScaled(float rate) => (long)Math.Round(rate * (double)Scale, MidpointRounding.AwayFromZero);

        // Sature à int.MaxValue : un taux de réglage aberrant ne fait pas déborder les points.
        private static int RoundedProduct(int points, long rateScaled) =>
            (int)Math.Min(int.MaxValue, ((points * rateScaled) + (Scale / 2)) / Scale);

        private void Add(int points)
        {
            Score += points;
            BestScore = Math.Max(BestScore, Score);
        }
    }
}
