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
    /// <para>Score enregistré : seuls les points d'une rencontre validée par le serveur comptent pour les
    /// classements (annexe A). <see cref="Score"/> et <see cref="Multiplier"/> sont ce que le joueur voit
    /// pendant sa partie, hors connexion compris ; <see cref="RecordedScore"/> en est la part marquée dans
    /// des rencontres créditées, et <see cref="BestScore"/> ne suit que celle-ci. Si le serveur refuse une
    /// rencontre ou ne peut pas la recevoir, <see cref="Unrecord"/> retire ses points de la part enregistrée ;
    /// s'il la crédite, <see cref="Reconcile"/> aligne score et multiplicateur sur les siens. Après une
    /// mort que le serveur n'a pas apprise, la série locale repart de zéro et ne reprend jamais la part
    /// de série que le serveur aurait gardée d'avant cette mort (ADR 0006).</para>
    /// </remarks>
    public sealed class StreakScore
    {
        // Précision des taux (multiplicateur, assistance) : dix-millièmes. Pas un réglage.
        private const long Scale = 10000;

        private readonly RobotsConfig _robots;
        private readonly long _bonusScaled;
        private readonly long _maxScaled;
        private readonly long _assistScaled;
        private long _bestSettled;
        private long _bestBeforeLastEnd;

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
            _bestSettled = bestScore;
            _bestBeforeLastEnd = bestScore;
        }

        /// <summary>Fin d'une série, avec son score à enregistrer (zéro compris).</summary>
        public event Action<long>? Ended;

        /// <summary>Robots détruits par ce joueur depuis le début de la série.</summary>
        public int Kills { get; private set; }

        /// <summary>Score de la série en cours, tel qu'il est affiché : points enregistrés ou non.</summary>
        public long Score { get; private set; }

        /// <summary>Part de <see cref="Score"/> marquée dans des rencontres créditées par le serveur.</summary>
        public long RecordedScore { get; private set; }

        /// <summary>Plus haut score ENREGISTRÉ atteint en une seule série, série en cours comprise.</summary>
        public long BestScore => Math.Max(_bestSettled, RecordedScore);

        /// <summary>Numéro de la série en cours : il augmente de un à chaque <see cref="End"/>.</summary>
        public int Generation { get; private set; }

        /// <summary>Part enregistrée du score de la dernière série terminée.</summary>
        public long LastEndedRecordedScore { get; private set; }

        /// <summary>Multiplicateur appliqué au prochain robot détruit.</summary>
        public float Multiplier => MultiplierScaled / (float)Scale;

        private long MultiplierScaled => Math.Min(_maxScaled, Scale + (_bonusScaled * Kills));

        /// <summary>Ce joueur détruit un robot : ses points, multipliés par la série, puis la série avance.</summary>
        /// <param name="type">Type du robot détruit.</param>
        /// <param name="recorded">Faux pour une rencontre que le serveur ne créditera pas (hors connexion).</param>
        /// <returns>Points marqués.</returns>
        public int RegisterKill(RobotType type, bool recorded = true)
        {
            int points = RoundedProduct(_robots[type].Points, MultiplierScaled);
            Kills++;
            Add(points, recorded);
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
        /// <param name="killPoints">Points rendus par <see cref="RegisterKill"/> chez le tireur.</param>
        /// <param name="recorded">Faux pour une rencontre que le serveur ne créditera pas.</param>
        /// <returns>Points marqués.</returns>
        public int RegisterAssist(int killPoints, bool recorded = true)
        {
            int points = AssistPoints(killPoints);
            Add(points, recorded);
            return points;
        }

        /// <summary>Mort du joueur : rend le score affiché de la série et remet la série à zéro. La part
        /// à enregistrer est dans <see cref="LastEndedRecordedScore"/>.</summary>
        public long End()
        {
            long score = Score;
            LastEndedRecordedScore = RecordedScore;
            _bestBeforeLastEnd = _bestSettled;
            _bestSettled = Math.Max(_bestSettled, RecordedScore);
            Score = 0;
            RecordedScore = 0;
            Kills = 0;
            Generation++;
            Ended?.Invoke(score);
            return score;
        }

        /// <summary>
        /// Le serveur a refusé une rencontre, ou n'a pas pu la recevoir : ses points ne sont pas
        /// enregistrés. Le score affiché ne change pas.
        /// </summary>
        /// <param name="generation"><see cref="Generation"/> de la série où ces points ont été marqués :
        /// la série en cours ou celle qui vient de finir. Une série plus ancienne n'est pas corrigée.</param>
        /// <param name="points">Points marqués comme enregistrés pendant cette rencontre.</param>
        public void Unrecord(int generation, long points)
        {
            if (points < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(points), points, "Points négatifs.");
            }

            if (generation == Generation)
            {
                RecordedScore = Math.Max(0, RecordedScore - points);
            }
            else if (generation == Generation - 1)
            {
                LastEndedRecordedScore = Math.Max(0, LastEndedRecordedScore - points);
                _bestSettled = Math.Max(_bestBeforeLastEnd, LastEndedRecordedScore);
            }
        }

        /// <summary>
        /// Le serveur a crédité une rencontre : son score de série et son multiplicateur font foi
        /// (<c>EncounterReward.StreakScore</c> et <c>Multiplier</c>, relevés après cette rencontre).
        /// L'écart avec ce qui avait été compté localement à la fin de la rencontre est reporté sur le
        /// score affiché, sa part enregistrée et le nombre de robots qui fait le multiplicateur ; les
        /// points marqués depuis sont gardés. Sans écart, rien ne change. Une hausse comble d'abord
        /// l'écart entre score affiché et part enregistrée, sans compter deux fois ces points à l'écran.
        /// </summary>
        /// <param name="generation"><see cref="Generation"/> de la série de cette rencontre : la série en
        /// cours, ou celle qui vient de finir (seul son score enregistré est alors corrigé).</param>
        /// <param name="recordedAtSummary"><see cref="RecordedScore"/> à la fin de la rencontre.</param>
        /// <param name="killsAtSummary"><see cref="Kills"/> à la fin de la rencontre.</param>
        /// <param name="serverScore">Score de série rendu par le serveur.</param>
        /// <param name="serverMultiplier">Multiplicateur rendu par le serveur. Au plafond, il ne dit
        /// plus combien de robots ont été détruits : le compte local est gardé s'il y est aussi.</param>
        /// <param name="lowerOnly">Vrai quand la série du serveur peut contenir une part antérieure à une
        /// mort qu'il n'a pas apprise (ADR 0006) : son score et son multiplicateur peuvent faire baisser
        /// ceux de la série locale, jamais les faire monter.</param>
        public void Reconcile(int generation, long recordedAtSummary, int killsAtSummary, long serverScore, float serverMultiplier, bool lowerOnly = false)
        {
            long delta = Math.Max(0, serverScore) - recordedAtSummary;
            delta = lowerOnly ? Math.Min(0, delta) : delta;
            if (generation == Generation - 1)
            {
                LastEndedRecordedScore = Math.Max(0, LastEndedRecordedScore + delta);
                _bestSettled = Math.Max(_bestBeforeLastEnd, LastEndedRecordedScore);
                return;
            }

            if (generation != Generation)
            {
                return;
            }

            if (delta < 0)
            {
                RecordedScore = Math.Max(0, RecordedScore + delta);
                Score = Math.Max(RecordedScore, Score + delta);
            }
            else
            {
                // Une hausse comble d'abord les points affichés mais non enregistrés (réponse illisible
                // alors que le serveur les avait crédités) : ils sont déjà dans le score affiché.
                long unrecorded = Math.Max(0, Score - RecordedScore);
                RecordedScore += delta;
                Score = Math.Max(RecordedScore, Score + Math.Max(0, delta - unrecorded));
            }
            long scaled = ToScaled(serverMultiplier);
            if (_bonusScaled <= 0 || float.IsNaN(serverMultiplier))
            {
                return;
            }

            long capKills = (_maxScaled - Scale + _bonusScaled - 1) / _bonusScaled;
            long serverKills = scaled >= _maxScaled
                ? Math.Max(killsAtSummary, capKills)
                : Math.Max(0, (scaled - Scale + (_bonusScaled / 2)) / _bonusScaled);
            long killsDelta = serverKills - killsAtSummary;
            Kills = (int)Math.Clamp(Kills + (lowerOnly ? Math.Min(0, killsDelta) : killsDelta), 0, int.MaxValue);
        }

        private static long ToScaled(float rate) => (long)Math.Round(rate * (double)Scale, MidpointRounding.AwayFromZero);

        // Sature à int.MaxValue : un taux de réglage aberrant ne fait pas déborder les points.
        private static int RoundedProduct(int points, long rateScaled) =>
            (int)Math.Min(int.MaxValue, ((points * rateScaled) + (Scale / 2)) / Scale);

        private void Add(int points, bool recorded)
        {
            Score += points;
            RecordedScore += recorded ? points : 0;
        }
    }
}
