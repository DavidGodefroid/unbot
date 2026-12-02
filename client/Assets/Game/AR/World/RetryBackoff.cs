using System;
using System.Collections.Generic;

namespace Game.AR.World
{
    /// <summary>
    /// Délai avant de relancer une tâche qui a échoué (la reconstruction du sol et de la
    /// navigation) : le délai de base double à chaque échec consécutif, jusqu'à un plafond, et
    /// revient au délai de base au premier succès. Une cause d'échec (type et message de
    /// l'exception, sous un <see cref="AggregateException"/> éventuel) n'est signalée qu'une
    /// fois entre deux succès, même si elle alterne avec une autre. Sans
    /// dépendance à Unity, un seul thread.
    /// </summary>
    public sealed class RetryBackoff
    {
        readonly float _baseDelay;
        readonly float _maxDelay;
        readonly HashSet<string> _reported = new HashSet<string>();

        /// <param name="baseDelay">Délai sans échec, en secondes, strictement positif.</param>
        /// <param name="maxDelay">Plafond du délai, en secondes, au moins <paramref name="baseDelay"/>.</param>
        public RetryBackoff(float baseDelay, float maxDelay)
        {
            if (!(baseDelay > 0f) || !(maxDelay >= baseDelay) || float.IsInfinity(maxDelay))
            {
                throw new ArgumentOutOfRangeException(nameof(maxDelay), "Délais invalides.");
            }

            _baseDelay = baseDelay;
            _maxDelay = maxDelay;
            Delay = baseDelay;
        }

        /// <summary>Délai avant la prochaine tentative, en secondes.</summary>
        public float Delay { get; private set; }

        /// <summary>Nombre d'échecs consécutifs.</summary>
        public int Failures { get; private set; }

        /// <summary>Note un succès : le délai revient à sa base, et une cause qui reviendrait
        /// ensuite serait de nouveau signalée.</summary>
        public void Succeeded()
        {
            Failures = 0;
            Delay = _baseDelay;
            _reported.Clear();
        }

        /// <summary>Note un échec et double le délai, sans dépasser le plafond. Vrai si la cause
        /// est nouvelle et doit être journalisée.</summary>
        public bool Failed(Exception exception)
        {
            Failures++;
            Delay = MathF.Min(_maxDelay, Delay * 2f);
            return _reported.Add(Cause(exception));
        }

        static string Cause(Exception exception)
        {
            while (exception is AggregateException aggregate && aggregate.InnerExceptions.Count == 1)
            {
                exception = aggregate.InnerExceptions[0];
            }

            return exception == null ? string.Empty : exception.GetType().FullName + ": " + exception.Message;
        }
    }
}
