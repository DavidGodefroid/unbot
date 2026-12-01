using System;

namespace Game.AR.Occupancy
{
    /// <summary>
    /// Réglages de la lecture de la profondeur d'un appareil : unités, échelle de confiance et
    /// orientation du capteur, selon le format de l'image de profondeur. Sans type AR Foundation.
    /// <para>TOUTES CES VALEURS SONT À CONFIRMER SUR APPAREIL. Elles viennent des sources d'ARKit
    /// et d'ARCore XR Plug-in 6.3.5 pour les formats, et de la documentation d'ARKit et d'ARCore
    /// pour les échelles de confiance ; les seuils ARCore ne sont fixés par aucune spec.</para>
    /// </summary>
    public sealed class DepthSourceSettings
    {
        /// <summary>Mètres par unité d'une profondeur en flottants 32 bits (ARKit, LiDAR).</summary>
        public float Float32DepthUnit { get; set; } = 1f;

        /// <summary>Mètres par unité d'une profondeur en entiers 16 bits (ARCore : millimètres).</summary>
        public float Uint16DepthUnit { get; set; } = 0.001f;

        /// <summary>Confiance brute à partir de laquelle une mesure est « moyenne », quand la
        /// profondeur est en flottants (ARKit : 0 basse, 1 moyenne, 2 haute).</summary>
        public byte Float32MediumConfidence { get; set; } = 1;

        /// <summary>Confiance brute à partir de laquelle une mesure est « haute », profondeur en flottants.</summary>
        public byte Float32HighConfidence { get; set; } = 2;

        /// <summary>Confiance brute à partir de laquelle une mesure est « moyenne », quand la
        /// profondeur est en entiers (ARCore : de 0 à 255). Coupure en tiers, à régler sur appareil.</summary>
        public byte Uint16MediumConfidence { get; set; } = 85;

        /// <summary>Confiance brute à partir de laquelle une mesure est « haute », profondeur en entiers.</summary>
        public byte Uint16HighConfidence { get; set; } = 170;

        /// <summary>Quarts de tour horaires qui redressent l'image du capteur quand l'écran est en
        /// portrait. 1 : la droite de l'image est le bas de l'écran (hypothèse pour le capteur
        /// arrière, sur ARKit comme sur ARCore).</summary>
        public int PortraitClockwiseQuarterTurns { get; set; } = 1;

        /// <summary>Ramène une confiance brute à trois niveaux.</summary>
        /// <param name="raw">Octet lu dans l'image de confiance.</param>
        /// <param name="float32Depth">Vrai si l'image de profondeur associée est en flottants.</param>
        public DepthConfidence Classify(byte raw, bool float32Depth)
        {
            byte medium = float32Depth ? Float32MediumConfidence : Uint16MediumConfidence;
            byte high = float32Depth ? Float32HighConfidence : Uint16HighConfidence;
            return raw >= high ? DepthConfidence.High : raw >= medium ? DepthConfidence.Medium : DepthConfidence.Low;
        }

        /// <summary>Copie validée de ces réglages.</summary>
        /// <exception cref="ArgumentException">Une valeur est hors de son domaine.</exception>
        public DepthSourceSettings ValidatedCopy()
        {
            bool unitsOk = Float32DepthUnit > 0f && Uint16DepthUnit > 0f
                && !float.IsInfinity(Float32DepthUnit) && !float.IsInfinity(Uint16DepthUnit);
            bool confidenceOk = Float32MediumConfidence <= Float32HighConfidence && Uint16MediumConfidence <= Uint16HighConfidence;
            if (!unitsOk || !confidenceOk || PortraitClockwiseQuarterTurns < 0 || PortraitClockwiseQuarterTurns > 3)
            {
                throw new ArgumentException("Réglages de source de profondeur hors domaine.");
            }

            return (DepthSourceSettings)MemberwiseClone();
        }
    }
}
