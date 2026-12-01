using Game.Core.Contracts;

namespace Game.AR.Tiers
{
    /// <summary>État d'une capacité rapportée par un sous-système AR.</summary>
    public enum CapabilitySupport
    {
        /// <summary>Le sous-système ne sait pas encore.</summary>
        Unknown = 0,
        Unsupported = 1,
        Supported = 2,
    }

    /// <summary>
    /// Règle de classement d'un appareil en niveau A, B ou C (spec, section 4), à partir des
    /// seules capacités rapportées par les sous-systèmes AR. Aucune liste de modèles. Sans Unity.
    /// </summary>
    public static class DeviceTierRules
    {
        /// <summary>
        /// Classe l'appareil, ou renvoie faux tant que la réponse n'est pas connue.
        /// <list type="bullet">
        /// <item>A : profondeur d'environnement et fournisseur de maillage (ARKit avec LiDAR).</item>
        /// <item>B : profondeur d'environnement sans maillage (ARCore avec Depth API).</item>
        /// <item>C : pas de profondeur d'environnement, quel que soit le maillage, parce que la
        /// grille d'occupation des niveaux A et B se nourrit de la profondeur.</item>
        /// </list>
        /// </summary>
        /// <param name="sessionStarted">Faux tant que la session AR n'a pas démarré : avant, un
        /// fournisseur peut répondre « non pris en charge » à tort.</param>
        /// <param name="environmentDepth">Prise en charge de l'image de profondeur d'environnement.</param>
        /// <param name="meshingProvider">Vrai si le fournisseur AR actif a un sous-système de maillage.</param>
        /// <param name="tier">Niveau, si la méthode renvoie vrai.</param>
        public static bool TryClassify(
            bool sessionStarted,
            CapabilitySupport environmentDepth,
            bool meshingProvider,
            out DeviceTier tier)
        {
            tier = DeviceTier.C;
            if (!sessionStarted || environmentDepth == CapabilitySupport.Unknown)
            {
                return false;
            }

            if (environmentDepth == CapabilitySupport.Supported)
            {
                tier = meshingProvider ? DeviceTier.A : DeviceTier.B;
            }

            return true;
        }
    }
}
