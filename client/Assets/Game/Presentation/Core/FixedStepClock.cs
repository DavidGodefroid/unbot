using System;

namespace Game.Presentation
{
    /// <summary>
    /// Accumulateur de temps réel en pas fixes, avec la même règle que
    /// <c>GameSimulation.Advance</c> : autant de pas que le cumul en contient, au plus
    /// <see cref="MaxStepsPerTick"/> (le temps en trop est abandonné). Le reste de l'accumulateur
    /// donne <see cref="Alpha"/>, la fraction du pas suivant déjà écoulée, qui sert à interpoler
    /// l'affichage entre les deux derniers pas (rendu à 60 Hz d'une simulation à 30 Hz).
    /// </summary>
    public sealed class FixedStepClock
    {
        private const double Epsilon = 1e-9;
        private double _accumulator;

        public FixedStepClock(double stepSeconds, int maxStepsPerTick)
        {
            if (!(stepSeconds > 0.0) || double.IsPositiveInfinity(stepSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(stepSeconds));
            }

            if (maxStepsPerTick < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxStepsPerTick));
            }

            StepSeconds = stepSeconds;
            MaxStepsPerTick = maxStepsPerTick;
        }

        public double StepSeconds { get; }

        public int MaxStepsPerTick { get; }

        /// <summary>De 0 à 1 : part du pas suivant déjà écoulée.</summary>
        public float Alpha => (float)Math.Clamp(_accumulator / StepSeconds, 0.0, 1.0);

        /// <summary>Ajoute le temps écoulé et rend le nombre de pas à exécuter maintenant.</summary>
        public int Accumulate(double deltaSeconds)
        {
            if (!(deltaSeconds >= 0.0) || double.IsPositiveInfinity(deltaSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "Durée invalide.");
            }

            _accumulator += deltaSeconds;
            int steps = 0;
            while (_accumulator >= StepSeconds - Epsilon && steps < MaxStepsPerTick)
            {
                _accumulator = Math.Max(0.0, _accumulator - StepSeconds);
                steps++;
            }

            if (_accumulator >= StepSeconds)
            {
                _accumulator = 0.0;
            }

            return steps;
        }
    }
}
