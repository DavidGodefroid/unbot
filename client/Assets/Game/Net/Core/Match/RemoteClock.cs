using System;

namespace Game.Net.Match
{
    /// <summary>
    /// Estime l'horloge d'un émetteur distant (l'hôte pour les robots, chaque coéquipier pour
    /// sa pose) à partir des messages datés qu'il envoie : chaque réception donne
    /// <c>local − distant = décalage + latence</c>. La plus petite valeur d'une fenêtre glissante
    /// est le décalage augmenté de la latence minimale : la gigue ne fait qu'ajouter, elle est
    /// donc filtrée, et le retard d'interpolation n'a à couvrir que la gigue, pas la latence.
    /// <list type="bullet">
    /// <item><see cref="ToRemote"/> ne recule jamais et sa vitesse reste dans 1 ± <see cref="MaxSlewRate"/> :
    /// un changement d'estimation est rattrapé en douceur, sans saut d'animation.</item>
    /// <item>Un écart de plus de <see cref="SnapSeconds"/> (première mesure, horloge distante
    /// redémarrée, longue coupure) est appliqué d'un coup ; s'il fait reculer l'horloge, elle
    /// reste figée le temps de le rattraper.</item>
    /// <item>Une date distante qui recule de plus de <see cref="SnapSeconds"/> signale une
    /// horloge redémarrée (nouvel hôte) : l'estimation repart de zéro.</item>
    /// </list>
    /// Pas de verrou : à utiliser sur un seul thread.
    /// </summary>
    public sealed class RemoteClock
    {
        /// <summary>Durée de la fenêtre du minimum : assez longue pour contenir un paquet rapide, assez courte pour suivre une dérive.</summary>
        public const double WindowSeconds = 4;

        /// <summary>Correction maximale de la vitesse de l'horloge estimée (5 %).</summary>
        public const double MaxSlewRate = 0.05;

        /// <summary>Au-delà, l'estimation saute au lieu de glisser.</summary>
        public const double SnapSeconds = 0.5;

        private const int Capacity = 64;

        private readonly double[] _receivedAt = new double[Capacity];
        private readonly double[] _offsets = new double[Capacity];
        private int _count;
        private int _next;
        private double _latestRemote = double.NegativeInfinity;
        private double _applied;
        private double _lastLocal = double.NaN;
        private double _lastRemote = double.NegativeInfinity;

        /// <summary>Faux tant qu'aucune mesure n'a été reçue.</summary>
        public bool HasEstimate => _count > 0;

        /// <summary>Estimation courante de <c>local − distant</c>, latence minimale comprise.</summary>
        public double TargetOffset { get; private set; }

        /// <summary>Note la réception, à la date locale <paramref name="localSeconds"/>, d'un message daté <paramref name="remoteSeconds"/> par son émetteur.</summary>
        public void AddSample(double remoteSeconds, double localSeconds)
        {
            if (double.IsNaN(remoteSeconds) || double.IsInfinity(remoteSeconds) || double.IsNaN(localSeconds) || double.IsInfinity(localSeconds))
            {
                return;
            }

            if (remoteSeconds < _latestRemote - SnapSeconds)
            {
                Reset();
            }

            _latestRemote = Math.Max(_latestRemote, remoteSeconds);
            _receivedAt[_next] = localSeconds;
            _offsets[_next] = localSeconds - remoteSeconds;
            _next = (_next + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
            TargetOffset = WindowMinimum(localSeconds);
        }

        /// <summary>
        /// Date distante correspondant à la date locale <paramref name="localSeconds"/>, pour
        /// une horloge locale qui ne recule pas. <see cref="double.NaN"/> sans estimation.
        /// </summary>
        public double ToRemote(double localSeconds)
        {
            if (!HasEstimate)
            {
                return double.NaN;
            }

            double error = TargetOffset - _applied;
            if (double.IsNaN(_lastLocal) || Math.Abs(error) > SnapSeconds)
            {
                _applied = TargetOffset;
            }
            else
            {
                double step = MaxSlewRate * Math.Max(0, localSeconds - _lastLocal);
                _applied += Math.Max(-step, Math.Min(step, error));
            }

            _lastLocal = localSeconds;
            _lastRemote = Math.Max(_lastRemote, localSeconds - _applied);
            return _lastRemote;
        }

        /// <summary>Oublie tout : à appeler quand l'émetteur change (migration d'hôte).</summary>
        public void Reset()
        {
            _count = 0;
            _next = 0;
            _latestRemote = double.NegativeInfinity;
            _lastLocal = double.NaN;
            _lastRemote = double.NegativeInfinity;
            TargetOffset = 0;
        }

        private double WindowMinimum(double now)
        {
            double min = double.PositiveInfinity;
            for (int i = 0; i < _count; i++)
            {
                if (now - _receivedAt[i] <= WindowSeconds && _offsets[i] < min)
                {
                    min = _offsets[i];
                }
            }

            // La mesure qui vient d'arriver est toujours dans la fenêtre.
            return min;
        }
    }
}
