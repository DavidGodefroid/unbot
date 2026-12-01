using System;

namespace Game.AR.Tracking
{
    /// <summary>
    /// Réglages de la pose du joueur : fenêtre de la vitesse estimée et seuils de luminosité.
    /// La spec ne chiffre aucune de ces valeurs : toutes sont à confirmer sur appareil.
    /// </summary>
    public sealed class PoseSettings
    {
        /// <summary>Durée de la fenêtre sur laquelle la vitesse est moyennée, en secondes.
        /// Courte devant les 3 s de la pause de vitesse (spec, section 7), longue devant le
        /// tremblement de la main.</summary>
        public float VelocityWindow { get; set; } = 0.25f;

        /// <summary>Au-delà de cet écart entre deux poses, en secondes, l'estimation repart de
        /// zéro : l'appli était en pause ou le suivi perdu.</summary>
        public float MaxSampleGap { get; set; } = 0.5f;

        /// <summary>Vitesse au-delà de laquelle un déplacement entre deux poses est un saut du
        /// suivi (relocalisation) et non un mouvement, en mètres par seconde. 15 m/s font
        /// 54 km/h, bien au-dessus du seuil de pause de 15 km/h.</summary>
        public float MaxPlausibleSpeed { get; set; } = 15f;

        /// <summary>La lumière devient insuffisante sous cette luminosité moyenne
        /// (<c>ARLightEstimationData.averageBrightness</c>, de 0 à 1 environ).</summary>
        public float MinBrightness { get; set; } = 0.12f;

        /// <summary>La lumière redevient suffisante au-dessus de cette luminosité moyenne.</summary>
        public float ResumeBrightness { get; set; } = 0.18f;

        /// <summary>Copie validée de ces réglages.</summary>
        /// <exception cref="ArgumentException">Une valeur est hors de son domaine.</exception>
        public PoseSettings ValidatedCopy()
        {
            // Une somme finie prouve que chaque terme est fini (ni NaN ni infini).
            float sum = VelocityWindow + MaxSampleGap + MaxPlausibleSpeed + MinBrightness + ResumeBrightness;
            if (float.IsNaN(sum) || float.IsInfinity(sum) || !(VelocityWindow > 0f) || !(MaxSampleGap > 0f)
                || !(MaxPlausibleSpeed > 0f) || MinBrightness < 0f || ResumeBrightness < MinBrightness)
            {
                throw new ArgumentException("Réglages de pose hors domaine.");
            }

            return (PoseSettings)MemberwiseClone();
        }
    }
}
