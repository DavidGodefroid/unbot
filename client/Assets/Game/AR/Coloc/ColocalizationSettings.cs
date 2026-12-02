using System;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Réglages de la colocalisation par QR code. Les trois premiers viennent de l'annexe E ;
    /// les autres ne sont chiffrés par aucune spec et sont à confirmer au test sur deux
    /// téléphones. <c>balance/</c> n'a pas de fichier pour l'AR : ce sont des constantes du
    /// client, comme <c>WorldSettings</c> et <c>PoseSettings</c>.
    /// </summary>
    public sealed class ColocalizationSettings
    {
        const float Degree = MathF.PI / 180f;

        /// <summary>Images où le suivi est stable des deux côtés, moyennées (annexe E : 10).</summary>
        public int RequiredSamples { get; set; } = 10;

        /// <summary>Une image dont le centre du code tombe à plus de cette distance de la
        /// moyenne rejette la fenêtre, en mètres (annexe E : 3 cm).</summary>
        public float MaxPositionSpread { get; set; } = 0.03f;

        /// <summary>Une image dont le lacet s'écarte de plus de cet angle de la moyenne rejette
        /// la fenêtre, en radians (annexe E : 2°).</summary>
        public float MaxAngleSpread { get; set; } = 2f * Degree;

        /// <summary>Inclinaison relative moyenne de la fenêtre, prise comme vecteur, au-delà de
        /// laquelle la fenêtre est rejetée, en radians (ADR 0011, point 5 : 1°). Deux repères
        /// alignés sur la gravité n'en ont aucune ; le bruit de suivi se moyenne.</summary>
        public float MaxTilt { get; set; } = 1f * Degree;

        /// <summary>Durée maximale d'une colocalisation, en secondes : au-delà, échec et bouton
        /// « resynchroniser ». Le jeton d'entrée vaut 2 minutes. NON CHIFFRÉE PAR LA SPEC.</summary>
        public float Timeout { get; set; } = 30f;

        /// <summary>Sans échantillon de l'hôte reçu depuis cela, en secondes, l'hôte a cessé de
        /// publier : la fenêtre est vidée. NON CHIFFRÉ PAR LA SPEC.</summary>
        public float MaxHostSampleAge { get; set; } = 0.5f;

        /// <summary>Intervalle moyen entre deux publications de l'hôte, en secondes : 10 Hz,
        /// la cadence de <c>PlayerState</c> (section 5).</summary>
        public float HostSendInterval { get; set; } = 0.1f;

        /// <summary>Écart maximal entre la date d'une image du nouveau joueur et celle de
        /// l'échantillon de l'hôte qui lui est apparié, en secondes (ADR 0011, point 4).</summary>
        public float PairingTolerance { get; set; } = 0.15f;

        /// <summary>Durée pendant laquelle une image du nouveau joueur attend l'échantillon de
        /// l'hôte de même date, en secondes : latence maximale tolérée plus
        /// <see cref="PairingTolerance"/>. NON CHIFFRÉE PAR LA SPEC.</summary>
        public float ObservationMemory { get; set; } = 1f;

        /// <summary>Copie validée de ces réglages.</summary>
        /// <exception cref="ArgumentException">Une valeur est hors de son domaine.</exception>
        public ColocalizationSettings ValidatedCopy()
        {
            float sum = MaxPositionSpread + MaxAngleSpread + MaxTilt + Timeout + MaxHostSampleAge + HostSendInterval + PairingTolerance + ObservationMemory;
            if (float.IsNaN(sum) || float.IsInfinity(sum) || RequiredSamples < 1 || !(MaxPositionSpread > 0f)
                || !(MaxAngleSpread > 0f) || !(MaxTilt > 0f) || !(Timeout > 0f) || !(MaxHostSampleAge > 0f) || !(HostSendInterval > 0f)
                || !(PairingTolerance > 0f) || !(ObservationMemory > PairingTolerance))
            {
                throw new ArgumentException("Réglages de colocalisation hors domaine.");
            }

            return (ColocalizationSettings)MemberwiseClone();
        }
    }
}
