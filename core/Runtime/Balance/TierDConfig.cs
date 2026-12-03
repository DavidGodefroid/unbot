namespace Game.Core.Balance
{
    /// <summary>
    /// <c>balance/tier_d.json</c> : réglages du niveau D, appareils sans ARCore, orientation seule
    /// (docs/adr/0016-appareils-sans-arcore.md, point 15). Chargé à part des sept fichiers de
    /// l'annexe D par <see cref="BalanceLoader.LoadTierD"/>, puis joint par <see cref="BalanceConfig.WithTierD"/>.
    /// </summary>
    public sealed class TierDConfig
    {
        internal TierDConfig(BalanceNode root)
        {
            EyeHeightMeters = root.Float("eye_height_m");
            ArenaRadiusMeters = root.Float("arena_radius_m");
            PlayableAreaSquareMeters = root.Float("playable_area_m2");
            CameraVerticalFovDegrees = root.Float("camera_vertical_fov_deg");
            PickupAimSeconds = root.Float("pickup_aim_s");
            RobotDamageMultiplier = root.Float("robot_damage_multiplier");
            BalanceNode motion = root.Object("motion_pause");
            MotionPauseWindowSeconds = motion.Float("window_s");
            MotionPauseAccelStdMps2 = motion.Float("accel_std_mps2");
            MotionPauseStillSeconds = motion.Float("still_s");
            SensorTimeoutSeconds = root.Float("sensor_timeout_s");
            MinLuminance = root.Float("min_luminance");
            DarkSeconds = root.Float("dark_s");
        }

        /// <summary>Hauteur du téléphone au-dessus du sol virtuel.</summary>
        public float EyeHeightMeters { get; }

        /// <summary>Rayon maximal d'apparition des robots.</summary>
        public float ArenaRadiusMeters { get; }

        /// <summary>Surface jouable déclarée au serveur et au générateur de rencontres, à la place de
        /// celle de la géométrie : elle fixe la taille des groupes par la règle existante.</summary>
        public float PlayableAreaSquareMeters { get; }

        /// <summary>Champ de vision vertical supposé de la caméra.</summary>
        public float CameraVerticalFovDegrees { get; }

        /// <summary>Temps de réticule sur un objet pour le ramasser.</summary>
        public float PickupAimSeconds { get; }

        /// <summary>Facteur appliqué aux dégâts de chaque tir de robot qui touche le joueur.</summary>
        public float RobotDamageMultiplier { get; }

        /// <summary>Fenêtre de mesure du mouvement de la pause de mouvement.</summary>
        public float MotionPauseWindowSeconds { get; }

        /// <summary>Écart-type de l'accélération au-delà duquel le jeu se met en pause.</summary>
        public float MotionPauseAccelStdMps2 { get; }

        /// <summary>Immobilité exigée avant de pouvoir reprendre.</summary>
        public float MotionPauseStillSeconds { get; }

        /// <summary>Silence du capteur d'orientation qui met en pause.</summary>
        public float SensorTimeoutSeconds { get; }

        /// <summary>Luminance moyenne (0 à 1) sous laquelle la caméra est jugée masquée.</summary>
        public float MinLuminance { get; }

        /// <summary>Durée sous <see cref="MinLuminance"/> avant la pause.</summary>
        public float DarkSeconds { get; }
    }
}
