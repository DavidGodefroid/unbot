using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.TierD
{
    /// <summary>
    /// Pause de mouvement du niveau D (ADR 0016, point 10), qui remplace la pause de vitesse : le
    /// joueur bouge si l'écart-type de la norme de l'accélération mesurée, sur une fenêtre de
    /// <see cref="TierDSettings.MotionPauseWindowSeconds"/>, dépasse
    /// <see cref="TierDSettings.MotionPauseAccelStdMps2"/>. La norme, gravité comprise, ne change
    /// pas quand on tourne le téléphone pour viser : seuls les chocs et le rebond de la marche la
    /// font varier. La reprise est possible après <see cref="TierDSettings.MotionPauseStillSeconds"/>
    /// d'immobilité. Un trou plus long que la fenêtre efface tout. Sans Unity.
    /// </summary>
    public sealed class MotionPauseDetector
    {
        /// <summary>Gravité standard, en m/s² : l'Input System 1.19.0 rend l'accéléromètre Android
        /// en g (<c>AndroidCompensateDirectionProcessor</c> : valeur multipliée par -1 / 9,80665).</summary>
        public const float StandardGravity = 9.80665f;

        readonly float _window;
        readonly float _threshold;
        readonly float _still;
        readonly Queue<(double Time, float Norm)> _samples = new Queue<(double, float)>();
        double _start = double.NaN;
        double _last = double.NaN;
        double _stillSince = double.NaN;

        public MotionPauseDetector(TierDSettings settings)
        {
            TierDSettings valid = settings.ValidatedCopy();
            (_window, _threshold, _still) = (valid.MotionPauseWindowSeconds, valid.MotionPauseAccelStdMps2, valid.MotionPauseStillSeconds);
        }

        /// <summary>Écart-type de la dernière fenêtre complète, en m/s².</summary>
        public float StandardDeviation { get; private set; }

        /// <summary>Vrai quand la dernière fenêtre complète dépasse le seuil : le jeu se met en pause.</summary>
        public bool IsMoving { get; private set; }

        /// <summary>Vrai après <see cref="TierDSettings.MotionPauseStillSeconds"/> sous le seuil.</summary>
        public bool CanResume { get; private set; }

        public void Reset()
        {
            _samples.Clear();
            (_start, _last, _stillSince) = (double.NaN, double.NaN, double.NaN);
            (StandardDeviation, IsMoving, CanResume) = (0f, false, false);
        }

        /// <param name="time">Date de l'échantillon, en secondes.</param>
        /// <param name="accelerationMps2">Accélération mesurée, gravité comprise, en m/s².</param>
        public void Add(double time, Vector3 accelerationMps2)
        {
            float norm = accelerationMps2.Length();
            if (double.IsNaN(time) || float.IsNaN(norm) || float.IsInfinity(norm) || time <= _last)
            {
                return;
            }

            if (time - _last > _window)
            {
                Reset();
            }

            if (_samples.Count == 0)
            {
                _start = time;
            }

            _samples.Enqueue((time, norm));
            _last = time;
            while (time - _samples.Peek().Time > _window)
            {
                _samples.Dequeue();
            }

            if (time - _start < _window)
            {
                return;
            }

            StandardDeviation = Deviation();
            IsMoving = StandardDeviation > _threshold;
            if (IsMoving)
            {
                _stillSince = double.NaN;
            }
            else if (double.IsNaN(_stillSince))
            {
                _stillSince = time;
            }

            CanResume = !IsMoving && time - _stillSince >= _still;
        }

        float Deviation()
        {
            double sum = 0.0;
            double squares = 0.0;
            foreach ((double _, float norm) in _samples)
            {
                sum += norm;
                squares += (double)norm * norm;
            }

            double mean = sum / _samples.Count;
            return (float)Math.Sqrt(Math.Max(0.0, (squares / _samples.Count) - (mean * mean)));
        }
    }
}
