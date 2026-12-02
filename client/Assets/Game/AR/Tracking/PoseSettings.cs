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

        /// <summary>Un pas entre deux poses plus rapide que cela, en mètres par seconde, et sans
        /// rapport avec la vitesse courante est un saut du suivi (relocalisation) s'il n'est pas
        /// confirmé par le pas suivant. 15 m/s font 54 km/h. Ce n'est pas un plafond : un
        /// déplacement soutenu plus rapide est mesuré tel quel.</summary>
        public float MaxPlausibleSpeed { get; set; } = 15f;

        /// <summary>Deux pas entre poses vont « à la même vitesse » si leurs vitesses diffèrent
        /// de moins que cette part de la plus grande des deux : un pas rapide confirmé par le
        /// suivant est un déplacement soutenu, pas un saut du suivi. Strictement entre 0 et 1.
        /// À ajuster au test sur appareil (ADR 0004).</summary>
        public float SustainedTolerance { get; set; } = 0.5f;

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
            float sum = VelocityWindow + MaxSampleGap + MaxPlausibleSpeed + MinBrightness + ResumeBrightness + SustainedTolerance;
            if (float.IsNaN(sum) || float.IsInfinity(sum) || !(VelocityWindow > 0f) || !(MaxSampleGap > 0f)
                || !(MaxPlausibleSpeed > 0f) || !(SustainedTolerance > 0f) || !(SustainedTolerance < 1f) || MinBrightness < 0f || ResumeBrightness < MinBrightness)
            {
                throw new ArgumentException("Réglages de pose hors domaine.");
            }

            return (PoseSettings)MemberwiseClone();
        }
    }
}
