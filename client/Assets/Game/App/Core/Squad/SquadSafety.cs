using System;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Pauses de sécurité, pause du joueur et rappel de pause pendant une escouade (section 7), quand la
    /// simulation solo est figée : les règles sont celles de <see cref="SafetySession"/> (<c>Game.Core</c>),
    /// avec l'hystérésis de reprise d'une seconde sous le seuil de vitesse, comptée aussi pendant la pause du
    /// joueur. Comme en solo, les causes de sécurité restent gelées pendant la pause du joueur. Le
    /// <see cref="Hud"/> lit la pause sur la session de sécurité et le combat sur la session d'escouade.
    /// </summary>
    public sealed class SquadSafety
    {
        private readonly SafetySession _session;
        private readonly IPlayerPose _pose;
        private bool _resumePressed;

        public SquadSafety(BalanceConfig config, IWorldGeometry geometry, IPlayerPose pose, PresentationSettings settings)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _pose = pose ?? throw new ArgumentNullException(nameof(pose));
            _session = new SafetySession(config.Safety);
            Hud = new HudModel(config, settings ?? throw new ArgumentNullException(nameof(settings)), _session, geometry ?? throw new ArgumentNullException(nameof(geometry)), pose);
        }

        /// <summary>HUD d'escouade : brancher <see cref="HudModel.Squad"/>.</summary>
        public HudModel Hud { get; }

        /// <summary>Pause demandée par le joueur (bouton pause, arrière-plan).</summary>
        public bool UserPaused => _session.UserPaused;

        /// <summary>Le joueur ne joue pas : pause du joueur ou de sécurité.</summary>
        public bool Paused => _session.IsPaused;

        public PauseReason Reason => _session.Reason;

        /// <summary>Bouton pause : comme en solo, il ne lève jamais une pause de sécurité.</summary>
        public void TogglePause() => _session.TogglePause();

        /// <summary>Arrière-plan : pause du joueur, levée seulement par lui.</summary>
        public void Suspend() => _session.Suspend();

        /// <summary>« Reprendre » : pris à la prochaine image, accepté seulement si
        /// <see cref="SafetySession.CanResume"/> (suivi, lumière, une seconde sous le seuil de vitesse) ;
        /// sinon ignoré, ni gardé ni appliqué plus tard.</summary>
        public void Resume() => _resumePressed = true;

        /// <summary>Une image : la sécurité avance du temps réel, pause du joueur comprise ; le HUD est mis à jour.</summary>
        public void Tick(double deltaSeconds, float verticalFovDegrees)
        {
            float dt = double.IsNaN(deltaSeconds) ? 0f : (float)Math.Max(0d, deltaSeconds);
            bool resume = _resumePressed;
            _resumePressed = false;
            SafetyEvents events = _session.Update(_pose, dt, resume);
            Hud.Update(events, dt, verticalFovDegrees);
        }
    }
}
