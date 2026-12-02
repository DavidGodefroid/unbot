using System;
using System.Numerics;

namespace Game.AR.Tracking
{
    /// <summary>
    /// Vitesse de la caméra, estimée à partir de ses positions successives : déplacement entre
    /// la plus ancienne et la plus récente des poses de la fenêtre, divisé par leur écart de
    /// temps. Une moyenne sur la fenêtre, donc : le tremblement de la main s'annule, un
    /// déplacement régulier ressort tel quel, quelle que soit sa vitesse (voiture, train).
    /// <para>Saut du suivi (relocalisation) : un pas plus rapide que
    /// <see cref="PoseSettings.MaxPlausibleSpeed"/> et sans rapport avec la vitesse courante
    /// est mis en attente. Si le pas suivant va à la même vitesse, c'est un déplacement
    /// rapide soutenu et les deux sont gardés ; sinon c'était un saut isolé : la fenêtre repart
    /// de la pose d'après le saut et la vitesse d'avant reste affichée entre-temps. Une
    /// vitesse élevée n'est donc jamais ramenée à zéro : la pause de sécurité au-dessus de
    /// 15 km/h (spec, section 7) en dépend.</para>
    /// <para>Sans Unity ; aucune allocation après la construction.</para>
    /// </summary>
    public sealed class VelocityEstimator
    {
        const int Capacity = 64;

        readonly PoseSettings _settings;
        readonly Vector3[] _positions = new Vector3[Capacity];
        readonly double[] _times = new double[Capacity];
        int _first;
        int _count;
        bool _hasVelocity;
        bool _hasPending;
        Vector3 _pendingPosition;
        double _pendingTime;
        bool _hasStamp;
        long _lastStamp;

        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public VelocityEstimator(PoseSettings settings = null)
        {
            _settings = (settings ?? new PoseSettings()).ValidatedCopy();
        }

        /// <summary>Vitesse estimée, en mètres par seconde. Nulle tant que deux poses
        /// cohérentes n'ont pas été reçues depuis la construction ou <see cref="Reset"/>.</summary>
        public Vector3 Velocity { get; private set; }

        /// <summary>Oublie tout : à appeler quand le suivi est perdu.</summary>
        public void Reset()
        {
            _count = 0;
            _hasVelocity = false;
            _hasPending = false;
            _hasStamp = false;
            Velocity = Vector3.Zero;
        }

        /// <summary>
        /// Ajoute la pose d'une image de rendu, datée par l'horodatage de l'image caméra AR dont
        /// elle vient. Une pose dont l'horodatage n'a pas changé depuis la précédente est
        /// ignorée : le rendu (60 Hz) peut aller plus vite que la caméra (30 Hz), et une pose
        /// répétée datée par le rendu ferait chuter la vitesse rendue. Le temps est celui de la
        /// pose, jamais celui du rendu. Pour le reste, comme <see cref="Add"/>.
        /// </summary>
        /// <param name="position">Position de la caméra, dans n'importe quel repère fixe.</param>
        /// <param name="timestampNs">Horodatage de l'image caméra, en nanosecondes.</param>
        /// <returns>Vrai si la pose est nouvelle et a été prise en compte.</returns>
        public bool AddFrame(Vector3 position, long timestampNs)
        {
            if (_hasStamp && timestampNs == _lastStamp)
            {
                return false;
            }

            _hasStamp = true;
            _lastStamp = timestampNs;
            Add(position, timestampNs * 1e-9);
            return true;
        }

        /// <summary>
        /// Ajoute la pose d'une image. Une position ou un temps non fini est ignoré. Un temps
        /// qui recule ou un trou plus long que <see cref="PoseSettings.MaxSampleGap"/> font
        /// repartir l'estimation de cette pose, à vitesse nulle. Un saut isolé est écarté sans
        /// toucher à la vitesse ; un déplacement rapide soutenu est rendu tel quel, avec une
        /// image de retard à son début.
        /// </summary>
        /// <param name="position">Position de la caméra, dans n'importe quel repère fixe.</param>
        /// <param name="time">Temps de l'image, en secondes.</param>
        public void Add(Vector3 position, double time)
        {
            float sum = position.X + position.Y + position.Z;
            if (float.IsNaN(sum) || float.IsInfinity(sum) || double.IsNaN(time) || double.IsInfinity(time))
            {
                return;
            }

            if (_count == 0)
            {
                Push(position, time);
                return;
            }

            int last = (_first + _count - 1) % Capacity;
            double elapsed = time - (_hasPending ? _pendingTime : _times[last]);
            if (elapsed == 0.0)
            {
                // Même image vue deux fois : la position la plus récente remplace l'autre.
                if (_hasPending)
                {
                    _pendingPosition = position;
                }
                else
                {
                    _positions[last] = position;
                    Update();
                }

                return;
            }

            if (elapsed < 0.0 || elapsed > _settings.MaxSampleGap)
            {
                Reset();
                Push(position, time);
                return;
            }

            if (_hasPending)
            {
                Vector3 suspect = (_pendingPosition - _positions[last]) / (float)(_pendingTime - _times[last]);
                Vector3 next = (position - _pendingPosition) / (float)elapsed;
                _hasPending = false;
                if (Sustained(suspect, next))
                {
                    // Deux pas rapides de suite à la même vitesse : un vrai déplacement.
                    Push(_pendingPosition, _pendingTime);
                    Push(position, time);
                    return;
                }

                // Saut isolé : les poses d'avant sont dans un autre repère. La fenêtre repart
                // de la pose d'après le saut ; la vitesse d'avant le saut reste affichée.
                _count = 0;
                Push(_pendingPosition, _pendingTime);
                last = _first;
            }

            Vector3 step = (position - _positions[last]) / (float)elapsed;
            if (step.Length() > _settings.MaxPlausibleSpeed && !(_hasVelocity && Sustained(Velocity, step)))
            {
                _hasPending = true;
                _pendingPosition = position;
                _pendingTime = time;
                return;
            }

            Push(position, time);
        }

        bool Sustained(Vector3 a, Vector3 b)
        {
            float fastest = MathF.Max(a.Length(), b.Length());
            return Vector3.Distance(a, b) <= _settings.SustainedTolerance * fastest;
        }

        void Push(Vector3 position, double time)
        {
            // Sort de la fenêtre ce qui est trop vieux, en gardant toujours la pose précédente.
            while (_count > 1 && (time - _times[(_first + 1) % Capacity] >= _settings.VelocityWindow || _count == Capacity))
            {
                _first = (_first + 1) % Capacity;
                _count--;
            }

            int slot = (_first + _count) % Capacity;
            _positions[slot] = position;
            _times[slot] = time;
            _count++;
            Update();
        }

        void Update()
        {
            int last = (_first + _count - 1) % Capacity;
            double span = _times[last] - _times[_first];
            if (_count >= 2 && span > 0.0)
            {
                Velocity = (_positions[last] - _positions[_first]) / (float)span;
                _hasVelocity = true;
            }
        }
    }
}
