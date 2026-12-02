using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>Ce qui s'est passé pendant un appel à <see cref="SafetySession.Update"/>.</summary>
    [Flags]
    public enum SafetyEvents
    {
        None = 0,

        /// <summary>Entrée en pause de sécurité ; la raison est <see cref="SafetySession.Reason"/>.</summary>
        Paused = 1,

        /// <summary>Pause de sécurité levée par la reprise manuelle.</summary>
        Resumed = 2,

        /// <summary>Une tranche de jeu de <see cref="SafetyConfig.BreakReminderMinutes"/> vient de s'écouler
        /// (total dans <see cref="SafetySession.BreakReminderMinutes"/>).</summary>
        BreakReminder = 4,
    }

    /// <summary>
    /// Garde-fous de la section 7, utilisables hors de <see cref="GameSimulation"/> (escouade) : pauses
    /// de sécurité (vitesse, suivi, lumière ; règles de <c>SafetyMonitor</c>), pause du joueur, reprise
    /// manuelle et rappel de pause après chaque tranche de jeu. <see cref="GameSimulation"/> s'en sert
    /// aussi, sans la pause du joueur que l'appli tient à part en solo.
    /// </summary>
    /// <remarks>
    /// <para>Reprise : <see cref="CanResume"/> exige le suivi, la lumière et <see cref="ResumeSettleSeconds"/>
    /// de temps continu sous le seuil de vitesse, compté aussi pendant la pause du joueur. Une demande
    /// de reprise faite sans cela est ignorée (ni gardée, ni appliquée plus tard) : on ne reprend pas en
    /// roulant, même quand la pause affichée est une perte de suivi.</para>
    /// <para>Pendant la pause du joueur, les causes de sécurité ne sont pas évaluées et le temps de jeu
    /// n'avance pas ; seul le temps sous le seuil de vitesse compte. Le rappel compte le temps de jeu hors
    /// pause ; une pause ne remet pas le compte à zéro.</para>
    /// <para>Le temps de jeu est une somme de pas en double précision : avec des pas de 1/30 s il tombe
    /// au pas près pendant plus de cent heures. Aucune allocation par appel.</para>
    /// </remarks>
    public sealed class SafetySession
    {
        /// <summary>Temps continu sous le seuil de vitesse avant de permettre la reprise, en secondes.
        /// Constante technique (hystérésis contre le clignotement autour de 15 km/h), pas un réglage.</summary>
        public const float ResumeSettleSeconds = 1f;

        // Tolérance sur une somme de pas en simple précision, pas un réglage.
        private const float TimeEpsilon = 1e-4f;
        private const float MetersPerSecondToKmh = 3.6f;

        private readonly SafetyConfig _config;
        private readonly SafetyMonitor _monitor;
        private readonly float _settleSeconds;
        private readonly double _reminderPeriod;
        private float _slowSeconds;
        private bool _tracking = true;
        private bool _light = true;
        private double _playSeconds;
        private int _reminders;

        /// <param name="config">Réglages de <c>balance/safety.json</c>.</param>
        public SafetySession(SafetyConfig config)
            : this(config, ResumeSettleSeconds)
        {
        }

        /// <param name="config">Réglages de <c>balance/safety.json</c>.</param>
        /// <param name="settleSeconds">Hystérésis de reprise. <see cref="GameSimulation"/> passe zéro : en
        /// solo, l'appli applique déjà l'hystérésis (avec le temps de la pause du joueur, qu'elle seule voit)
        /// avant de donner le front de reprise.</param>
        internal SafetySession(SafetyConfig config, float settleSeconds)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _monitor = new SafetyMonitor(config);
            _settleSeconds = settleSeconds;
            _slowSeconds = settleSeconds; // au départ, rien ne dit que le joueur roule
            _reminderPeriod = config.BreakReminderMinutes * 60.0;
        }

        /// <summary>Raison de la pause de sécurité ; <see cref="PauseReason.None"/> hors pause de sécurité,
        /// même pendant la pause du joueur.</summary>
        public PauseReason Reason => _monitor.Reason;

        public bool IsSafetyPaused => _monitor.IsPaused;

        /// <summary>Pause demandée par le joueur (bouton pause, arrière-plan).</summary>
        public bool UserPaused { get; private set; }

        /// <summary>Le joueur ne joue pas : pause du joueur ou de sécurité.</summary>
        public bool IsPaused => UserPaused || _monitor.IsPaused;

        /// <summary>En pause, la vitesse a dépassé le seuil dans la dernière <see cref="ResumeSettleSeconds"/>.</summary>
        public bool StillFast => IsPaused && _slowSeconds < _settleSeconds - TimeEpsilon;

        /// <summary>« Reprendre » serait accepté : en pause, suivi et lumière présents, vitesse retombée
        /// depuis <see cref="ResumeSettleSeconds"/> (état à la dernière mise à jour).</summary>
        public bool CanResume => IsPaused && _tracking && _light && !StillFast;

        /// <summary>Secondes passées sans interruption au-dessus du seuil de vitesse, hors pause.</summary>
        public float FastSeconds => _monitor.FastSeconds;

        /// <summary>Temps de jeu hors pause, en secondes.</summary>
        public double PlaySeconds => _playSeconds;

        /// <summary>Temps de jeu restant avant le prochain rappel ; infini si le rappel est désactivé.</summary>
        public float BreakReminderSecondsLeft => _reminderPeriod > 0.0
            ? (float)Math.Max(0.0, ((_reminders + 1) * _reminderPeriod) - _playSeconds)
            : float.PositiveInfinity;

        /// <summary>Minutes de jeu annoncées par le dernier rappel, zéro avant le premier.</summary>
        public int BreakReminderMinutes => _reminders * _config.BreakReminderMinutes;

        /// <summary>Bouton pause : met en pause, ou lève la pause du joueur. Il ne lève jamais une pause de sécurité.</summary>
        public void TogglePause() => UserPaused = !UserPaused;

        /// <summary>Arrière-plan : pause du joueur, levée seulement par lui.</summary>
        public void Suspend() => UserPaused = true;

        /// <summary>Évalue un intervalle de temps réel ou un pas.</summary>
        /// <param name="pose">Pose de la caméra du joueur, lue maintenant.</param>
        /// <param name="dt">Durée écoulée, en secondes ; négative ou NaN vaut zéro.</param>
        /// <param name="resumePressed">« Reprendre » vient d'être appuyé : lève la pause du joueur et la pause
        /// de sécurité si <see cref="CanResume"/> (évalué sur cette pose), sinon ne fait rien.</param>
        public SafetyEvents Update(IPlayerPose pose, float dt, bool resumePressed)
        {
            _ = pose ?? throw new ArgumentNullException(nameof(pose));
            dt = dt > 0f ? dt : 0f;
            bool fast = pose.Velocity.Length() * MetersPerSecondToKmh > _config.SpeedPauseKmh;
            _slowSeconds = fast ? 0f : MathF.Min(_settleSeconds, _slowSeconds + dt);
            _tracking = pose.IsTracking;
            _light = pose.IsLightSufficient;
            bool resume = resumePressed && CanResume;
            if (resume)
            {
                UserPaused = false;
            }

            if (UserPaused)
            {
                return SafetyEvents.None;
            }

            bool wasPaused = _monitor.IsPaused;
            if (_monitor.Update(pose, dt, resume))
            {
                return wasPaused ? SafetyEvents.Resumed : SafetyEvents.Paused;
            }

            if (wasPaused)
            {
                return SafetyEvents.None;
            }

            _playSeconds += dt;
            if (_reminderPeriod > 0.0 && _playSeconds >= ((_reminders + 1) * _reminderPeriod) - TimeEpsilon)
            {
                _reminders++;
                return SafetyEvents.BreakReminder;
            }

            return SafetyEvents.None;
        }
    }
}
