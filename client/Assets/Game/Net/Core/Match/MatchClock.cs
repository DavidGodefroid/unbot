using System;
using System.Collections.Generic;

namespace Game.Net.Match
{
    /// <summary>
    /// Horloge du match vue du client (ADR 0012) : secondes du match autoritaire, soit
    /// <c>ServerFrame.tick</c> / 15 (ADR 0010, point 7), estimées à partir des trames reçues.
    /// Chaque trame donne <c>local − tick/15 = décalage + latence de descente + attente</c> ; le
    /// minimum d'une fenêtre glissante de <see cref="WindowSeconds"/> filtre la gigue, comme
    /// <see cref="RemoteClock"/>. L'estimation est donc en retard de la latence minimale du serveur
    /// vers ce client : l'hôte et le nouveau joueur datent leurs captures avec la leur, et ces deux
    /// retards se compensent en grande partie (ADR 0012, conséquences). Un tick qui recule (autre
    /// match) efface la fenêtre. Sûr entre threads : alimenté par le thread du socket, lu par celui
    /// de la simulation.
    /// </summary>
    public sealed class MatchClock
    {
        public const double WindowSeconds = 4;

        /// <summary>Pas du match autoritaire par seconde (section 5).</summary>
        public const double TicksPerSecond = 15;

        private readonly object _gate = new object();
        private readonly Queue<(double Local, double Offset)> _window = new Queue<(double, double)>();
        private double _offset;
        private uint _lastTick;

        public bool HasEstimate
        {
            get
            {
                lock (_gate)
                {
                    return _window.Count > 0;
                }
            }
        }

        /// <summary>Trame du match reçue : son <c>tick</c> et l'instant local de sa réception.</summary>
        public void AddFrame(uint tick, double localSeconds)
        {
            lock (_gate)
            {
                if (_window.Count > 0 && tick < _lastTick)
                {
                    _window.Clear();
                }

                _lastTick = tick;
                while (_window.Count > 0 && _window.Peek().Local < localSeconds - WindowSeconds)
                {
                    _window.Dequeue();
                }

                _window.Enqueue((localSeconds, localSeconds - (tick / TicksPerSecond)));
                double min = double.PositiveInfinity;
                foreach ((double _, double offset) in _window)
                {
                    min = Math.Min(min, offset);
                }

                _offset = min;
            }
        }

        /// <summary>Heure du match (secondes) d'un instant local de <c>IClock</c> ; NaN sans estimation.</summary>
        public double ToMatchSeconds(double localSeconds)
        {
            lock (_gate)
            {
                return _window.Count > 0 ? localSeconds - _offset : double.NaN;
            }
        }

        /// <summary>Instant local d'une heure du match ; NaN sans estimation.</summary>
        public double ToLocalSeconds(double matchSeconds)
        {
            lock (_gate)
            {
                return _window.Count > 0 ? matchSeconds + _offset : double.NaN;
            }
        }
    }
}
