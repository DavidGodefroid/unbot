using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>Pourquoi la simulation est en pause (section 7).</summary>
    public enum PauseReason
    {
        None = 0,

        /// <summary>Vitesse au-dessus du seuil pendant la durée fixée (15 km/h pendant 3 s).</summary>
        Speed = 1,

        /// <summary>Suivi AR perdu.</summary>
        TrackingLost = 2,

        /// <summary>Luminosité trop faible pour la profondeur.</summary>
        LowLight = 3,
    }

    /// <summary>
    /// Pauses de sécurité (docs/spec.md, section 7) : pause automatique si la vitesse dépasse
    /// strictement le seuil sans interruption pendant la durée fixée, si le suivi AR est perdu ou
    /// si la lumière manque ; reprise manuelle seulement.
    /// </summary>
    /// <remarks>
    /// La vitesse est la norme du vecteur de <see cref="IPlayerPose.Velocity"/>. Suivi et lumière
    /// mettent en pause dès le premier pas. La demande de reprise est ignorée tant que le suivi ou
    /// la lumière manquent ; après une pause de vitesse elle est acceptée tout de suite, et le
    /// décompte repart de zéro : un joueur toujours trop rapide est remis en pause après la même durée.
    /// Si une autre cause apparaît pendant la pause, <see cref="Reason"/> la reflète. Une pause de
    /// vitesse reprend sa raison <see cref="PauseReason.Speed"/> dès que suivi et lumière reviennent
    /// tant que la vitesse dépasse encore le seuil : une coupure brève du suivi en roulant ne doit pas
    /// faire passer la pause pour une simple perte de suivi.
    /// Niveau D (ADR 0016, point 10) : le mouvement signalé par l'appelant compte comme une vitesse au-dessus
    /// du seuil, et met en pause dès le premier pas, avec la raison <see cref="PauseReason.Speed"/>.
    /// </remarks>
    internal sealed class SafetyMonitor
    {
        // Tolérance sur une somme de pas en simple précision, pas un réglage.
        private const float TimeEpsilon = 1e-4f;
        private const float MetersPerSecondToKmh = 3.6f;

        private readonly SafetyConfig _config;
        private float _fastSeconds;
        private bool _pausedForSpeed;

        public SafetyMonitor(SafetyConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public PauseReason Reason { get; private set; }

        public bool IsPaused => Reason != PauseReason.None;

        /// <summary>Secondes passées sans interruption au-dessus du seuil de vitesse.</summary>
        public float FastSeconds => _fastSeconds;

        /// <summary>Évalue un pas. Rend vrai si l'état de pause vient de changer (entrée ou reprise).</summary>
        /// <param name="moving">Niveau D : mouvement détecté par l'accéléromètre ; toujours faux ailleurs.</param>
        public bool Update(IPlayerPose pose, float dt, bool resumeRequested, bool moving = false)
        {
            PauseReason blocker = !pose.IsTracking ? PauseReason.TrackingLost
                : !pose.IsLightSufficient ? PauseReason.LowLight
                : PauseReason.None;
            bool fast = moving || pose.Velocity.Length() * MetersPerSecondToKmh > _config.SpeedPauseKmh;
            if (IsPaused)
            {
                if (blocker != PauseReason.None)
                {
                    Reason = blocker;
                    return false;
                }

                if (_pausedForSpeed && fast)
                {
                    Reason = PauseReason.Speed;
                }

                if (!resumeRequested)
                {
                    return false;
                }

                Reason = PauseReason.None;
                _fastSeconds = 0f;
                _pausedForSpeed = false;
                return true;
            }

            _fastSeconds = fast ? _fastSeconds + dt : 0f;
            if (blocker == PauseReason.None && (moving || _fastSeconds >= _config.SpeedPauseDurationSeconds - TimeEpsilon))
            {
                blocker = PauseReason.Speed;
            }

            if (blocker == PauseReason.None)
            {
                return false;
            }

            Reason = blocker;
            _pausedForSpeed = blocker == PauseReason.Speed;
            _fastSeconds = 0f;
            return true;
        }
    }
}
