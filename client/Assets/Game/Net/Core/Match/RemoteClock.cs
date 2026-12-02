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
    /// <item>Dans une même base (<see cref="Epoch"/>), <see cref="ToRemote"/> ne recule jamais et
    /// sa vitesse reste dans 1 ± <see cref="MaxSlewRate"/> : un petit changement d'estimation est
    /// rattrapé en douceur, sans saut d'animation.</item>
    /// <item>Nouvelle base, appliquée d'un coup, même en arrière : écart de plus de
    /// <see cref="SnapSeconds"/> entre l'estimation et l'horloge appliquée, horloge distante
    /// redémarrée (date qui recule de plus de <see cref="SnapSeconds"/>, nouvel hôte), ou
    /// émetteur en retard : pendant <see cref="LateWindowSeconds"/>, chaque mesure arrive plus
    /// de <see cref="LateSeconds"/> après l'horloge appliquée (saccade de l'émetteur dont le
    /// <c>tick</c> a perdu du temps, route plus lente). Sans cela, aucun instantané n'arriverait
    /// plus avant la date rendue et l'entité resterait figée. Une piste d'interpolation repart
    /// de zéro quand <see cref="Epoch"/> change.</item>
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

        /// <summary>Retard d'une mesure sur l'horloge appliquée au-delà duquel elle est « en retard » :
        /// le retard de rendu (<see cref="Interpolation.DelaySeconds"/>), qu'elle ne couvre plus.</summary>
        public const double LateSeconds = Interpolation.DelaySeconds;

        /// <summary>Durée pendant laquelle toutes les mesures doivent être en retard pour changer de base :
        /// assez longue pour qu'une pointe de gigue isolée ne compte pas, assez courte pour que le gel se voie peu.</summary>
        public const double LateWindowSeconds = 0.5;

        /// <summary>Nombre minimal de mesures en retard (5 à 10 Hz) avant de changer de base.</summary>
        private const int LateSamples = 4;

        private const int Capacity = 64;

        private readonly double[] _receivedAt = new double[Capacity];
        private readonly double[] _offsets = new double[Capacity];
        private int _count;
        private int _next;
        private double _latestRemote = double.NegativeInfinity;
        private double _applied;
        private double _lastLocal = double.NaN;
        private double _lastRemote = double.NegativeInfinity;
        private double _floor = double.NegativeInfinity; // les mesures reçues avant ne comptent plus
        private double _lateSince = double.NaN;
        private int _lateCount;

        /// <summary>Change à chaque nouvelle base : les dates rendues avant et après ne se comparent pas.</summary>
        public int Epoch { get; private set; }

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

            double offset = localSeconds - remoteSeconds;
            bool applied = !double.IsNaN(_lastLocal);
            if (HasEstimate && offset > (applied ? _applied : TargetOffset) + LateSeconds)
            {
                if (double.IsNaN(_lateSince))
                {
                    _lateSince = localSeconds;
                    _lateCount = 0;
                }

                _lateCount++;
            }
            else
            {
                _lateSince = double.NaN;
            }

            _latestRemote = Math.Max(_latestRemote, remoteSeconds);
            _receivedAt[_next] = localSeconds;
            _offsets[_next] = offset;
            _next = (_next + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
            if (_lateCount >= LateSamples && localSeconds - _lateSince >= LateWindowSeconds - 1e-9)
            {
                _floor = _lateSince; // l'émetteur a pris du retard : les mesures d'avant sont périmées
                _lateSince = double.NaN;
                _lateCount = 0;
                TargetOffset = WindowMinimum(localSeconds);
                NewBase();
                return;
            }

            TargetOffset = WindowMinimum(localSeconds);
            if (applied && Math.Abs(TargetOffset - _applied) > SnapSeconds)
            {
                NewBase();
            }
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

            if (double.IsNaN(_lastLocal))
            {
                _applied = TargetOffset;
            }
            else
            {
                double error = TargetOffset - _applied;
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
            _floor = double.NegativeInfinity;
            _lateSince = double.NaN;
            _lateCount = 0;
            TargetOffset = 0;
            Epoch++;
        }

        /// <summary>Applique l'estimation d'un coup, même en arrière, dans une nouvelle base.</summary>
        private void NewBase()
        {
            _applied = TargetOffset;
            _lastRemote = double.NegativeInfinity;
            Epoch++;
        }

        private double WindowMinimum(double now)
        {
            double min = double.PositiveInfinity;
            for (int i = 0; i < _count; i++)
            {
                if (now - _receivedAt[i] <= WindowSeconds && _receivedAt[i] >= _floor && _offsets[i] < min)
                {
                    min = _offsets[i];
                }
            }

            // La mesure qui vient d'arriver est toujours dans la fenêtre.
            return min;
        }
    }
}
