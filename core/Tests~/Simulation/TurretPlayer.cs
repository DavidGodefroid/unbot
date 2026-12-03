using System;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Joueur simulé du niveau D (ADR 0016) : immobile, il ne fait que tourner le téléphone et tirer.
    /// Il vise le point faible du robot non détruit le plus proche, avec une erreur tirée d'un générateur
    /// semé, presse la détente un pas sur deux (pistolet semi-automatique) et recharge à chargeur vide.
    /// En pause il demande la reprise. Sa position n'est jamais modifiée.
    /// </summary>
    internal sealed class TurretPlayer
    {
        private readonly GameSimulation _simulation;
        private readonly FakePlayerPose _pose;
        private readonly SeededRandom _random;
        private readonly float _aimErrorDegrees;
        private bool _pressedLastStep;

        public TurretPlayer(GameSimulation simulation, FakePlayerPose pose, ulong seed, float aimErrorDegrees)
        {
            _simulation = simulation;
            _pose = pose;
            _random = new SeededRandom(seed);
            _aimErrorDegrees = aimErrorDegrees;
        }

        /// <summary>Tourne la pose et rend l'entrée du pas suivant.</summary>
        public PlayerInput Next()
        {
            if (_simulation.State != GameState.Combat)
            {
                _pressedLastStep = false;
                return new PlayerInput(resume: _simulation.State == GameState.Paused);
            }

            Robot? target = null;
            float best = float.PositiveInfinity;
            foreach (Robot robot in _simulation.Robots)
            {
                float distance = Vector3.Distance(robot.Position, _pose.Position);
                if (robot.State != RobotState.Destroyed && distance < best)
                {
                    best = distance;
                    target = robot;
                }
            }

            if (target == null)
            {
                _pressedLastStep = false;
                return default;
            }

            Vector3 aim = RobotBody.WeakPointOf(target.Config, target.Position);
            float error = Vector3.Distance(aim, _pose.Position) * MathF.Tan(_aimErrorDegrees * MathF.PI / 180f);
            Vector3 jitter = new Vector3((_random.NextFloat() * 2f) - 1f, (_random.NextFloat() * 2f) - 1f, 0f) * error;
            _pose.LookAt(aim + jitter);
            if (_simulation.Magazine == 0)
            {
                _pressedLastStep = false;
                return new PlayerInput(reload: !_simulation.IsReloading);
            }

            bool press = !_pressedLastStep;
            _pressedLastStep = press;
            return new PlayerInput(triggerHeld: press, triggerPressed: press);
        }
    }
}
