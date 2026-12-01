using System;
using System.Numerics;

namespace Game.AR.Tracking
{
    /// <summary>
    /// Vitesse de la caméra, estimée à partir de ses positions successives : déplacement entre
    /// la plus ancienne et la plus récente des poses de la fenêtre, divisé par leur écart de
    /// temps. Une moyenne sur la fenêtre, donc : le tremblement de la main s'annule, un
    /// déplacement régulier ressort tel quel. Sans Unity ; aucune allocation après la construction.
    /// </summary>
    public sealed class VelocityEstimator
    {
        const int Capacity = 64;

        readonly PoseSettings _settings;
        readonly Vector3[] _positions = new Vector3[Capacity];
        readonly double[] _times = new double[Capacity];
        int _first;
        int _count;

        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public VelocityEstimator(PoseSettings settings = null)
        {
            _settings = (settings ?? new PoseSettings()).ValidatedCopy();
        }

        /// <summary>Vitesse estimée, en mètres par seconde. Nulle tant que la fenêtre ne
        /// contient pas deux poses.</summary>
        public Vector3 Velocity { get; private set; }

        /// <summary>Oublie tout : à appeler quand le suivi est perdu.</summary>
        public void Reset()
        {
            _count = 0;
            Velocity = Vector3.Zero;
        }

        /// <summary>
        /// Ajoute la pose d'une image. Une position ou un temps non fini est ignoré. Un temps
        /// qui recule, un trou plus long que <see cref="PoseSettings.MaxSampleGap"/> ou un saut
        /// plus rapide que <see cref="PoseSettings.MaxPlausibleSpeed"/> font repartir
        /// l'estimation de cette pose, à vitesse nulle.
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

            if (_count > 0)
            {
                int last = (_first + _count - 1) % Capacity;
                double elapsed = time - _times[last];
                if (elapsed == 0.0)
                {
                    // Même image vue deux fois : la position la plus récente remplace l'autre.
                    _positions[last] = position;
                    Update();
                    return;
                }

                float jump = Vector3.Distance(position, _positions[last]);
                if (elapsed < 0.0 || elapsed > _settings.MaxSampleGap || jump > _settings.MaxPlausibleSpeed * elapsed)
                {
                    Reset();
                }
            }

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
            Velocity = _count >= 2 && span > 0.0 ? (_positions[last] - _positions[_first]) / (float)span : Vector3.Zero;
        }
    }
}
