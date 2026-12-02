namespace Game.Net
{
    /// <summary>
    /// Conversion, SUR L'APPAREIL, de la position approximative en cellule (sections 6 et 7) : seul
    /// l'index quitte le téléphone. Une implémentation ne garde, ne journalise et ne transmet
    /// jamais les coordonnées reçues.
    /// </summary>
    public interface ICellIndexer
    {
        /// <summary>
        /// Index H3 de résolution 9 du point, en hexadécimal minuscule sur 15 caractères. Chaîne vide
        /// si le point n'est pas sur le globe (valeur non finie, latitude hors de [-90, 90],
        /// longitude hors de [-180, 180]) : le jeu continue alors comme sans localisation.
        /// </summary>
        string CellOf(double latitudeDegrees, double longitudeDegrees);
    }

    /// <summary>Forme d'une cellule du contrat (docs/rpc.md).</summary>
    public static class CellIndex
    {
        public const int Resolution = 9;

        public const int Length = 15;

        /// <summary>Vrai pour 15 chiffres hexadécimaux minuscules d'une cellule de résolution 9 (« 89… »).
        /// Contrôle de forme seulement : le serveur valide l'index.</summary>
        public static bool IsWellFormed(string cell)
        {
            if (cell == null || cell.Length != Length || cell[0] != '8' || cell[1] != '9')
            {
                return false;
            }

            foreach (char c in cell)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Vrai si le point est sur le globe.</summary>
        public static bool IsOnGlobe(double latitudeDegrees, double longitudeDegrees)
        {
            // Les comparaisons sont fausses pour NaN.
            return latitudeDegrees >= -90d && latitudeDegrees <= 90d && longitudeDegrees >= -180d && longitudeDegrees <= 180d;
        }
    }
}
