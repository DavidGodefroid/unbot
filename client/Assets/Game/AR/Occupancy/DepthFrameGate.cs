namespace Game.AR.Occupancy
{
    /// <summary>
    /// Décide si une image de profondeur est nouvelle, d'après son horodatage. Le rendu tourne
    /// plus vite que le capteur de profondeur : sans ce filtre, la même image serait intégrée
    /// plusieurs fois et compterait autant de fois dans les compteurs de la grille.
    /// </summary>
    public sealed class DepthFrameGate
    {
        readonly int _step;
        double _accepted = double.NaN;
        int _new;

        /// <param name="step">Une image nouvelle sur ce nombre est à lire
        /// (<see cref="OccupancySettings.DepthFrameStep"/>) ; au moins 1.</param>
        public DepthFrameGate(int step = 1)
        {
            if (step < 1)
            {
                throw new System.ArgumentOutOfRangeException(nameof(step));
            }

            _step = step;
        }

        /// <summary>Vrai si cet horodatage diffère du dernier accepté, ou si aucun ne l'a été.
        /// Un horodatage non numérique est toujours nouveau : on ne peut rien en conclure.</summary>
        public bool IsNew(double timestamp)
        {
            // Toute comparaison avec NaN est fausse : couvre « aucun accepté » et « non numérique ».
            return !(timestamp == _accepted);
        }

        /// <summary>À appeler pour une image nouvelle (<see cref="IsNew"/>), avant de la lire :
        /// faux si elle est sautée, une sur <c>step</c> seulement étant lue. Une image sautée est
        /// retenue comme acceptée : elle ne revient pas aux images suivantes du rendu.</summary>
        public bool TakeTurn(double timestamp)
        {
            _new = (_new + 1) % _step;
            if (_new != 0)
            {
                _accepted = timestamp;
                return false;
            }

            return true;
        }

        /// <summary>Retient l'horodatage de l'image qui vient d'être lue en entier.</summary>
        public void Accept(double timestamp)
        {
            _accepted = timestamp;
        }

        /// <summary>Oublie le dernier horodatage : la prochaine image sera nouvelle.</summary>
        public void Reset()
        {
            _accepted = double.NaN;
        }
    }
}
