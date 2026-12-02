using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Immobilité du téléphone de l'hôte d'après l'accéléromètre (section 5, étape 3) : tant
    /// qu'il bouge, l'appli affiche « ne bougez pas ». Le téléphone est immobile quand, sur une
    /// fenêtre de <see cref="Duration"/> secondes sans trou, aucun échantillon ne s'écarte de
    /// la moyenne de la fenêtre de plus de <see cref="Threshold"/> fois sa norme. La moyenne
    /// est la gravité : le seuil est une part de la gravité, indépendante de l'unité du capteur
    /// (g ou m/s²). Une rotation déplace la gravité dans les axes du téléphone : elle compte
    /// aussi comme un mouvement (3° font 5 % de g).
    /// </summary>
    public sealed class StillnessDetector
    {
        /// <summary>Écart toléré, en part de la gravité. Le tremblement d'une main qui tient un
        /// téléphone est de l'ordre du centième de g. NON CHIFFRÉ PAR LA SPEC.</summary>
        public const float DefaultThreshold = 0.05f;

        /// <summary>Durée d'immobilité exigée, en secondes. NON CHIFFRÉE PAR LA SPEC.</summary>
        public const float DefaultDuration = 0.5f;

        /// <summary>Un trou plus long entre deux échantillons, en secondes, efface la fenêtre :
        /// le capteur s'est arrêté, rien ne dit que le téléphone n'a pas bougé.</summary>
        public const float MaxGap = 0.2f;

        readonly Queue<(double Time, Vector3 Value)> _window = new Queue<(double, Vector3)>();
        double _windowStart = double.NaN;
        double _lastTime = double.NaN;

        public StillnessDetector(float threshold = DefaultThreshold, float duration = DefaultDuration)
        {
            if (!(threshold > 0f) || !(duration > 0f) || float.IsInfinity(threshold) || float.IsInfinity(duration))
            {
                throw new ArgumentOutOfRangeException(nameof(threshold), "Seuil ou durée d'immobilité hors domaine.");
            }

            Threshold = threshold;
            Duration = duration;
        }

        public float Threshold { get; }

        public float Duration { get; }

        /// <summary>Vrai quand le téléphone est immobile depuis au moins <see cref="Duration"/>.</summary>
        public bool IsStill { get; private set; }

        public void Reset()
        {
            _window.Clear();
            _windowStart = double.NaN;
            _lastTime = double.NaN;
            IsStill = false;
        }

        /// <summary>Ajoute un échantillon de l'accéléromètre, gravité comprise.</summary>
        /// <param name="time">Instant de l'échantillon, en secondes, croissant.</param>
        /// <param name="acceleration">Accélération mesurée, dans les axes du téléphone.</param>
        public void Add(double time, Vector3 acceleration)
        {
            float check = acceleration.X + acceleration.Y + acceleration.Z;
            if (float.IsNaN(check) || float.IsInfinity(check) || double.IsNaN(time))
            {
                Reset();
                return;
            }

            if (_window.Count > 0)
            {
                if (time <= _lastTime || time - _lastTime > MaxGap)
                {
                    Reset();
                }
            }

            if (_window.Count == 0)
            {
                _windowStart = time;
            }

            _window.Enqueue((time, acceleration));
            while (_window.Count > 1 && time - _window.Peek().Time > Duration)
            {
                _window.Dequeue();
            }

            _lastTime = time;

            // Un échantillon de mouvement reste dans la fenêtre pendant Duration : l'immobilité
            // ne revient qu'une fois qu'il en est sorti.
            IsStill = time - _windowStart >= Duration && AllNearMean();
        }

        bool AllNearMean()
        {
            Vector3 mean = Vector3.Zero;
            foreach ((double _, Vector3 v) in _window)
            {
                mean += v;
            }

            mean /= _window.Count;
            float limit = Threshold * mean.Length();
            foreach ((double _, Vector3 v) in _window)
            {
                if (!(Vector3.Distance(v, mean) <= limit))
                {
                    return false;
                }
            }

            return limit > 0f;
        }
    }
}
