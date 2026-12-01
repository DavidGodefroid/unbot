namespace Game.AR.Occupancy
{
    /// <summary>
    /// Décide si une image de profondeur est nouvelle, d'après son horodatage. Le rendu tourne
    /// plus vite que le capteur de profondeur : sans ce filtre, la même image serait intégrée
    /// plusieurs fois et compterait autant de fois dans les compteurs de la grille.
    /// </summary>
    public sealed class DepthFrameGate
    {
        double _accepted = double.NaN;

        /// <summary>Vrai si cet horodatage diffère du dernier accepté, ou si aucun ne l'a été.
        /// Un horodatage non numérique est toujours nouveau : on ne peut rien en conclure.</summary>
        public bool IsNew(double timestamp)
        {
            // Toute comparaison avec NaN est fausse : couvre « aucun accepté » et « non numérique ».
            return !(timestamp == _accepted);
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
