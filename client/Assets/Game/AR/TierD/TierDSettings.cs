using System;

namespace Game.AR.TierD
{
    /// <summary>
    /// Réglages du niveau D lus dans <c>balance/tier_d.json</c> (ADR 0016, point 15). Mêmes noms que
    /// <c>Game.Core.Balance.TierDConfig</c>, que <c>Game.App</c> recopie ici. Aucune valeur par
    /// défaut : un réglage oublié rend la copie invalide au lieu d'un chiffre inventé.
    /// </summary>
    public sealed class TierDSettings
    {
        /// <summary><c>eye_height_m</c> : hauteur du téléphone au-dessus du sol virtuel.</summary>
        public float EyeHeightMeters { get; set; } = float.NaN;

        /// <summary><c>arena_radius_m</c> : rayon maximal d'apparition.</summary>
        public float ArenaRadiusMeters { get; set; } = float.NaN;

        /// <summary><c>playable_area_m2</c> : surface jouable déclarée.</summary>
        public float PlayableAreaSquareMeters { get; set; } = float.NaN;

        /// <summary><c>camera_vertical_fov_deg</c> : champ de vision vertical de la caméra.</summary>
        public float CameraVerticalFovDegrees { get; set; } = float.NaN;

        /// <summary><c>motion_pause.window_s</c>.</summary>
        public float MotionPauseWindowSeconds { get; set; } = float.NaN;

        /// <summary><c>motion_pause.accel_std_mps2</c>.</summary>
        public float MotionPauseAccelStdMps2 { get; set; } = float.NaN;

        /// <summary><c>motion_pause.still_s</c>.</summary>
        public float MotionPauseStillSeconds { get; set; } = float.NaN;

        /// <summary><c>sensor_timeout_s</c> : silence du capteur d'orientation qui met en pause.</summary>
        public float SensorTimeoutSeconds { get; set; } = float.NaN;

        /// <summary><c>min_luminance</c> : luminance moyenne (0 à 1) sous laquelle la caméra est
        /// jugée masquée.</summary>
        public float MinLuminance { get; set; } = float.NaN;

        /// <summary><c>dark_s</c> : durée sous <see cref="MinLuminance"/> avant la pause.</summary>
        public float DarkSeconds { get; set; } = float.NaN;

        /// <summary>Copie validée de ces réglages. <c>pickup_aim_s</c> et
        /// <c>robot_damage_multiplier</c> sont lus par <c>Game.Core</c>, pas ici.</summary>
        /// <exception cref="ArgumentException">Une valeur manque ou est hors de son domaine.</exception>
        public TierDSettings ValidatedCopy()
        {
            bool ok = Positive(EyeHeightMeters) && Positive(ArenaRadiusMeters) && Positive(PlayableAreaSquareMeters)
                && Positive(CameraVerticalFovDegrees) && CameraVerticalFovDegrees < 180f
                && Positive(MotionPauseWindowSeconds) && Positive(MotionPauseAccelStdMps2) && Positive(MotionPauseStillSeconds)
                && Positive(SensorTimeoutSeconds) && Positive(DarkSeconds)
                && MinLuminance >= 0f && MinLuminance <= 1f;
            if (!ok)
            {
                throw new ArgumentException("Réglages du niveau D absents ou hors domaine.");
            }

            return (TierDSettings)MemberwiseClone();
        }

        static bool Positive(float value) => value > 0f && !float.IsInfinity(value);
    }
}
