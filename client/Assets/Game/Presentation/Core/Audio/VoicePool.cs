using System;

namespace Game.Presentation
{
    /// <summary>
    /// Attribution des voix de la sortie son, en C# pur : une voix libre d'abord ; sinon on vole la
    /// voix de plus basse priorité, la plus ancienne, et seulement si elle ne passe pas avant le son
    /// demandé. Les pas mécaniques (priorité la plus basse) ne coupent donc jamais un tir ni une
    /// explosion ; ils se volent entre eux. Aucune allocation après la construction.
    /// </summary>
    public sealed class VoicePool
    {
        private readonly double[] _end;
        private readonly double[] _start;
        private readonly int[] _priority;

        public VoicePool(int voices)
        {
            if (voices < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(voices), voices, "Au moins une voix.");
            }

            _end = new double[voices];
            _start = new double[voices];
            _priority = new int[voices];
        }

        public int Count => _end.Length;

        /// <summary>Voix qui jouera un son de <paramref name="seconds"/> à partir de
        /// <paramref name="now"/>, ou −1 si toutes jouent un son plus prioritaire.</summary>
        public int Acquire(double now, double seconds, int priority)
        {
            int best = -1;
            for (int i = 0; i < _end.Length; i++)
            {
                if (_end[i] <= now)
                {
                    best = i;
                    break;
                }

                bool weaker = best < 0 || _priority[i] < _priority[best] || (_priority[i] == _priority[best] && _start[i] < _start[best]);
                if (_priority[i] <= priority && weaker)
                {
                    best = i;
                }
            }

            if (best >= 0)
            {
                _start[best] = now;
                _end[best] = now + Math.Max(0d, seconds);
                _priority[best] = priority;
            }

            return best;
        }

        /// <summary>La voix est libre à <paramref name="now"/>.</summary>
        public bool IsFree(int voice, double now) => _end[voice] <= now;
    }
}
