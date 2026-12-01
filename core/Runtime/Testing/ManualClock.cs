using System;
using Game.Core.Contracts;

namespace Game.Core.Testing
{
    /// <summary>Horloge qui n'avance que sur demande.</summary>
    public sealed class ManualClock : IClock
    {
        public ManualClock(double startSeconds = 0d)
        {
            ElapsedSeconds = startSeconds;
        }

        /// <inheritdoc />
        public double ElapsedSeconds { get; private set; }

        /// <summary>Avance de <paramref name="seconds"/> secondes, jamais en arrière.</summary>
        public void Advance(double seconds)
        {
            if (!(seconds >= 0d))
            {
                throw new ArgumentOutOfRangeException(nameof(seconds), "L'horloge est monotone.");
            }

            ElapsedSeconds += seconds;
        }
    }
}
