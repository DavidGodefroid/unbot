using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;

namespace Game.Presentation
{
    /// <summary>Panneau affiché par-dessus la caméra.</summary>
    public enum HudScreen
    {
        Scan = 0,
        Combat = 1,
        Pause = 2,
        Recovery = 3,
    }

    /// <summary>
    /// Tout ce que le HUD affiche (annexe C, « HUD de combat » et « Écrans »), calculé à partir de
    /// l'état de <see cref="GameSimulation"/> et de ses événements. La vue ne fait que recopier ces
    /// valeurs : aucune règle n'y est écrite. Les textes sont des clés de <see cref="TextKey"/>.
    /// </summary>
    public sealed class HudModel
    {
        private const float DegreesToRadians = MathF.PI / 180f;
        private const float MetersPerSecondToKmh = 3.6f;

        /// <summary>Temps continu sous le seuil de vitesse avant de permettre « Reprendre », en
        /// secondes. Constante technique (hystérésis contre le clignotement du bouton autour de
        /// 15 km/h), pas une règle d'équilibrage.</summary>
        public const float ResumeSettleSeconds = 1f;

        // Tolérance sur une somme de pas en simple précision.
        private const float TimeEpsilon = 1e-4f;

        private readonly BalanceConfig _config;
        private readonly PresentationSettings _settings;
        private readonly GameSimulation _simulation;
        private readonly SafetySession _safety;
        private readonly IWorldGeometry _geometry;
        private readonly IPlayerPose _pose;
        private float _breakReminderLeft;

        // Temps continu sous le seuil de vitesse ; au départ, rien ne dit que le joueur roule.
        private float _slowSeconds = ResumeSettleSeconds;

        public HudModel(
            BalanceConfig config,
            PresentationSettings settings,
            GameSimulation simulation,
            IWorldGeometry geometry,
            IPlayerPose pose)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));
            _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _pose = pose ?? throw new ArgumentNullException(nameof(pose));
            Refresh(false, 60f);
        }

        /// <summary>HUD d'escouade : pauses, reprise et rappel lus sur <paramref name="safety"/> (section 7),
        /// combat sur <see cref="Squad"/> ; aucune simulation solo. Mis à jour par
        /// <see cref="Update(SafetyEvents, float, float)"/>.</summary>
        public HudModel(
            BalanceConfig config,
            PresentationSettings settings,
            SafetySession safety,
            IWorldGeometry geometry,
            IPlayerPose pose)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _safety = safety ?? throw new ArgumentNullException(nameof(safety));
            _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _pose = pose ?? throw new ArgumentNullException(nameof(pose));
            Refresh(false, 60f);
        }

        public HudScreen Screen { get; private set; }

        public int Health { get; private set; }

        public int MaxHealth { get; private set; }

        /// <summary>Remplissage de la barre de vie, de 0 à 1, fraction de régénération comprise.</summary>
        public float HealthFraction { get; private set; }

        private TierState _tierState = new TierState();
        private bool _still;

        /// <summary>Niveau d'appareil de la session, partagé avec l'écran Escouade : l'appli donne la
        /// même instance aux deux et pose le niveau une fois (<see cref="TierState.SetTier"/>).</summary>
        public TierState TierState
        {
            get => _tierState;
            set => _tierState = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Niveau retenu. Au niveau D (ADR 0016) : pas d'icône « À couvert », bouton
        /// « Recentrer », jauge de ramassage, raisons de pause propres, reprise après immobilité
        /// (<see cref="SetStill"/>). Les autres niveaux gardent le comportement d'avant.</summary>
        public DeviceTier Tier => _tierState.Tier;

        /// <summary>Icône « à couvert » : aucun robot n'a de ligne dégagée vers la caméra. Jamais au
        /// niveau D, où le joueur n'est jamais à couvert (ADR 0016, point 6).</summary>
        public bool InCover { get; private set; }

        public string WeaponKey { get; private set; }

        public int Magazine { get; private set; }

        /// <summary>Munitions en réserve ; sans objet si <see cref="ReserveUnlimited"/>.</summary>
        public int Reserve { get; private set; }

        /// <summary>Vrai pour le pistolet (section 2 : réserve illimitée).</summary>
        public bool ReserveUnlimited { get; private set; }

        public bool IsReloading { get; private set; }

        /// <summary>Rayon du réticule, en fraction de la demi-hauteur de l'écran : l'angle de
        /// dispersion projeté par la caméra, jamais sous <see cref="PresentationSettings.ReticleMinRadius"/>.</summary>
        public float ReticleRadius { get; private set; }

        public long StreakScore { get; private set; }

        public float Multiplier { get; private set; }

        /// <summary>« Hors connexion : score non enregistré » (ADR 0006) : le groupe présent est
        /// généré sur place, ou une part du score de série affiché ne sera pas enregistrée.</summary>
        public bool ScoreUnrecorded { get; private set; }

        /// <summary>Clé de la raison de la pause, <c>null</c> hors pause.</summary>
        public string PauseReasonKey { get; private set; }

        /// <summary>Faux tant que la cause d'une pause automatique dure : suivi perdu, lumière
        /// (la simulation ignore alors la demande de reprise), ou, quelle que soit la raison de la
        /// pause, joueur qui n'est pas resté <see cref="ResumeSettleSeconds"/> sans interruption sous
        /// le seuil de vitesse (sinon la reprise serait suivie d'une nouvelle pause trois secondes
        /// plus tard, en roulant, et le bouton clignoterait autour de 15 km/h).</summary>
        public bool CanResume { get; private set; }

        /// <summary>Consigne sous la raison de la pause (« Arrêtez-vous pour reprendre »), ou <c>null</c>.</summary>
        public string ResumeHintKey { get; private set; }

        /// <summary>Aire de sol détectée rapportée à l'aire exigée (4 m²), de 0 à 1.</summary>
        public float ScanAreaFraction { get; private set; }

        /// <summary>Durée du scan rapportée à la durée minimale (3 s), de 0 à 1.</summary>
        public float ScanTimeFraction { get; private set; }

        /// <summary>Conseil « bougez lentement le téléphone… » après 15 s de scan (annexe A).</summary>
        public bool ScanHint { get; private set; }

        /// <summary>Secondes de récupération restantes, arrondies vers le haut ; 0 hors récupération.</summary>
        public int RecoverySeconds { get; private set; }

        /// <summary>Score de la dernière série terminée, pour l'écran de récupération.</summary>
        public long LastStreakScore { get; private set; }

        /// <summary>Vrai si une part de <see cref="LastStreakScore"/> ne sera pas enregistrée : jouée hors
        /// connexion, ou refusée par le serveur. Une réponse encore attendue ou perdue ne le lève pas : la
        /// prédiction du cœur (<c>PredictedLastStreakRecordedScore</c>) la compte encore.</summary>
        public bool LastStreakUnrecorded { get; private set; }

        /// <summary>« Espace insuffisant, déplacez-vous » : aucun robot n'a trouvé où apparaître.</summary>
        public bool NoRoom { get; private set; }

        /// <summary>Rappel de pause affiché (section 7).</summary>
        public bool BreakReminder => _breakReminderLeft > 0f;

        /// <summary>Minutes de jeu annoncées par le dernier rappel de pause.</summary>
        public int BreakReminderMinutes { get; private set; }

        /// <summary>En escouade : la session d'escouade remplace la simulation pour le combat ; la
        /// simulation ne sert plus qu'aux pauses de sécurité et au rappel de pause (section 7).</summary>
        public ISquadHudSource Squad { get; set; }

        /// <summary>Titre de l'écran Récupération : hors de combat (solo), ou à terre (escouade).</summary>
        public string RecoveryTitleKey { get; private set; } = TextKey.RecoveryTitle;

        /// <summary>Relève en cours, de 0 à 1, quand le joueur est à terre en escouade ; 0 sinon.</summary>
        public float ReviveProgress { get; private set; }

        /// <summary>Bouton « Recentrer » (niveau D, en combat) : ramène le cap courant face aux robots.</summary>
        public bool ShowRecenter => Tier == DeviceTier.D && Screen == HudScreen.Combat;

        /// <summary>Ramassage au réticule (niveau D, ADR 0016 point 7), de 0 à 1, fourni par l'état du jeu.</summary>
        public float PickupAimProgress { get; private set; }

        /// <summary>Jauge de ramassage autour du réticule : niveau D, en combat, un objet visé.</summary>
        public bool ShowPickupGauge => Tier == DeviceTier.D && Screen == HudScreen.Combat && PickupAimProgress > 0f;


        public static string WeaponKeyOf(WeaponId weapon)
        {
            return weapon == WeaponId.AssaultRifle ? TextKey.WeaponAssaultRifle
                : weapon == WeaponId.SniperRifle ? TextKey.WeaponSniperRifle
                : TextKey.WeaponPistol;
        }

        public static string PauseKeyOf(PauseReason reason)
        {
            return reason == PauseReason.Speed ? TextKey.PauseSpeed
                : reason == PauseReason.TrackingLost ? TextKey.PauseTrackingLost
                : reason == PauseReason.LowLight ? TextKey.PauseLowLight
                : TextKey.PauseManual;
        }

        /// <summary>Raison de pause selon le niveau. Au niveau D (ADR 0016, point 10), les pauses de
        /// vitesse, de suivi et de lumière sont celles du mouvement, du capteur d'orientation muet et
        /// de la caméra masquée ou trop sombre.</summary>
        public static string PauseKeyOf(PauseReason reason, DeviceTier tier)
        {
            if (tier != DeviceTier.D)
            {
                return PauseKeyOf(reason);
            }

            return reason == PauseReason.Speed ? TextKey.PauseMotionTierD
                : reason == PauseReason.TrackingLost ? TextKey.PauseSensorTierD
                : reason == PauseReason.LowLight ? TextKey.PauseCameraTierD
                : TextKey.PauseManual;
        }

        /// <summary>Progression du ramassage au réticule (0 à 1) ; hors bornes ou NaN : ramenée dans [0, 1].</summary>
        public void SetPickupAim(float progress)
        {
            PickupAimProgress = float.IsNaN(progress) ? 0f : Math.Clamp(progress, 0f, 1f);
        }

        /// <summary>Niveau D (ADR 0016, point 10) : vrai seulement après <c>tier_d.motion_pause.still_s</c>
        /// d'immobilité, d'après le détecteur de mouvement de l'appli ; faux par défaut. Au niveau D la
        /// vitesse vaut toujours 0 : c'est ce signal, pas la vitesse, qui permet « Reprendre » et retire la
        /// consigne. Pris en compte à la mise à jour suivante. Sans effet aux autres niveaux.</summary>
        public void SetStill(bool still)
        {
            _still = still;
        }

        /// <summary>Met le modèle à jour après un appel à <c>Advance</c>.</summary>
        /// <param name="events">Événements émis depuis la dernière mise à jour.</param>
        /// <param name="deltaSeconds">Temps réel écoulé, pour les messages temporaires et le temps passé
        /// sous le seuil de vitesse (<see cref="ResumeSettleSeconds"/>), pause du joueur comprise.</param>
        /// <param name="userPaused">Pause demandée par le joueur (bouton pause).</param>
        /// <param name="verticalFovDegrees">Champ de vision vertical de la caméra.</param>
        public void Update(IReadOnlyList<GameEvent> events, float deltaSeconds, bool userPaused, float verticalFovDegrees)
        {
            float dt = deltaSeconds > 0f ? deltaSeconds : 0f;
            _breakReminderLeft = MathF.Max(0f, _breakReminderLeft - dt);
            bool fast = _pose.Velocity.Length() * MetersPerSecondToKmh > _config.Safety.SpeedPauseKmh;
            _slowSeconds = fast ? 0f : MathF.Min(ResumeSettleSeconds, _slowSeconds + dt);
            for (int i = 0; events != null && i < events.Count; i++)
            {
                if (events[i].Kind == GameEventKind.BreakReminder)
                {
                    _breakReminderLeft = _settings.BreakReminderSeconds;
                    BreakReminderMinutes = events[i].Amount;
                }
            }

            Refresh(userPaused, verticalFovDegrees);
        }

        /// <summary>Escouade : met le modèle à jour après <c>SafetySession.Update</c>, dont
        /// <paramref name="events"/> est le résultat (rappel de pause).</summary>
        public void Update(SafetyEvents events, float deltaSeconds, float verticalFovDegrees)
        {
            _breakReminderLeft = MathF.Max(0f, _breakReminderLeft - (deltaSeconds > 0f ? deltaSeconds : 0f));
            if ((events & SafetyEvents.BreakReminder) != 0 && _safety != null)
            {
                _breakReminderLeft = _settings.BreakReminderSeconds;
                BreakReminderMinutes = _safety.BreakReminderMinutes;
            }

            Refresh(false, verticalFovDegrees);
        }

        /// <summary>« 12 / ∞ » ou « 30 / 90 ».</summary>
        public string AmmoText(TextTable texts)
        {
            string reserve = ReserveUnlimited ? texts.Get(TextKey.HudUnlimited) : TextTable.Number(Reserve);
            return texts.Format(TextKey.HudAmmo, TextTable.Number(Magazine), reserve);
        }

        /// <summary>Texte de l'écran Récupération : titre, compte à rebours, relève en escouade, score de la série.</summary>
        public string RecoveryText(TextTable texts)
        {
            _ = texts ?? throw new ArgumentNullException(nameof(texts));
            string text = texts.Get(RecoveryTitleKey) + "\n" + texts.Format(TextKey.RecoveryCountdown, TextTable.Number(RecoverySeconds));
            if (RecoveryTitleKey == TextKey.DownedTitle)
            {
                text += "\n" + texts.Format(TextKey.DownedRevive, TextTable.Number((int)MathF.Round(ReviveProgress * 100f)));
            }

            return text + "\n" + texts.Format(TextKey.RecoveryScore, TextTable.Number(LastStreakScore))
                + (LastStreakUnrecorded ? "\n" + texts.Get(TextKey.HudUnrecorded) : string.Empty);
        }

        /// <summary>« ×1,2 ».</summary>
        public string MultiplierText(TextTable texts) => texts.Format(TextKey.HudMultiplier, texts.OneDecimal(Multiplier));

        private static float Fraction(float value, float full)
        {
            return full > 0f ? Math.Clamp(value / full, 0f, 1f) : 1f;
        }

        private void Refresh(bool userPaused, float verticalFovDegrees)
        {
            if (_safety != null)
            {
                // Escouade : tout ce qui touche la sécurité vient de SafetySession (pause du joueur comprise).
                bool squadPaused = _safety.IsPaused;
                PauseReasonKey = squadPaused ? PauseKeyOf(_safety.Reason) : null;
                CanResume = _safety.CanResume;
                ResumeHintKey = _safety.StillFast ? TextKey.PauseSpeedStillFast : null;
                Screen = squadPaused ? HudScreen.Pause : HudScreen.Combat;
                if (Squad != null)
                {
                    RefreshSquad(squadPaused, verticalFovDegrees);
                }

                return;
            }

            GameSimulation sim = _simulation;
            SpawnConfig spawn = _config.Spawn;
            bool paused = userPaused || sim.State == GameState.Paused;
            Screen = paused ? HudScreen.Pause
                : sim.Phase == GameState.Scanning ? HudScreen.Scan
                : sim.Phase == GameState.Recovering ? HudScreen.Recovery
                : HudScreen.Combat;
            // Une pause de sécurité prime sur la pause du joueur : c'est sa raison qu'il faut lire.
            PauseReasonKey = paused ? PauseKeyOf(sim.PauseReason, Tier) : null;
            // Seuil franchi pendant la seconde passée : pas de reprise, quelle que soit la raison
            // (une perte de suivi en roulant ne doit pas ouvrir la porte).
            // Niveau D : la vitesse vaut toujours 0 ; l'immobilité vient du détecteur de mouvement.
            bool stillFast = paused && (Tier == DeviceTier.D ? !_still : _slowSeconds < ResumeSettleSeconds - TimeEpsilon);
            CanResume = paused && _pose.IsTracking && _pose.IsLightSufficient && !stillFast;
            ResumeHintKey = paused && stillFast ? TextKey.PauseSpeedStillFast : null;

            if (Squad != null)
            {
                RefreshSquad(paused, verticalFovDegrees);
                return;
            }

            RecoveryTitleKey = TextKey.RecoveryTitle;
            ReviveProgress = 0f;
            Health = sim.Health;
            MaxHealth = sim.MaxHealth;
            HealthFraction = Fraction(sim.HealthExact, sim.MaxHealth);
            InCover = sim.InCover && Tier != DeviceTier.D;

            WeaponKey = WeaponKeyOf(sim.Weapon);
            Magazine = sim.Magazine;
            int? reserve = sim.Reserve;
            ReserveUnlimited = !reserve.HasValue;
            Reserve = reserve ?? 0;
            IsReloading = sim.IsReloading;
            float halfFov = Math.Clamp(verticalFovDegrees, 1f, 179f) * 0.5f * DegreesToRadians;
            float spread = Math.Clamp(sim.SpreadDegrees, 0f, 89f) * DegreesToRadians;
            ReticleRadius = MathF.Max(_settings.ReticleMinRadius, MathF.Tan(spread) / MathF.Tan(halfFov));

            StreakScore = sim.StreakScore;
            Multiplier = sim.Multiplier;
            bool localGroup = sim.EncounterPhase == EncounterPhase.Active && !sim.IsEncounterCredited;
            ScoreUnrecorded = localGroup || sim.RecordedStreakScore < sim.StreakScore;

            ScanAreaFraction = Fraction(_geometry.DetectedFloorArea, spawn.ScanMinFloorAreaSquareMeters);
            ScanTimeFraction = Fraction(sim.ScanSeconds, spawn.ScanMinDurationSeconds);
            ScanHint = sim.Phase == GameState.Scanning && sim.ScanSeconds >= spawn.ScanHintAfterSeconds;

            RecoverySeconds = sim.Phase == GameState.Recovering ? (int)MathF.Ceiling(sim.RecoverySecondsRemaining) : 0;
            LastStreakScore = sim.LastStreakScore;
            LastStreakUnrecorded = sim.PredictedLastStreakRecordedScore < sim.LastStreakScore;
            NoRoom = sim.EncounterPhase == EncounterPhase.Placing;
        }

        /// <summary>Escouade : tout vient de <see cref="Squad"/>, sauf la pause (déjà posée).</summary>
        private void RefreshSquad(bool paused, float verticalFovDegrees)
        {
            ISquadHudSource squad = Squad;
            bool down = squad.Status == PlayerStatus.Downed || squad.Status == PlayerStatus.Recovering;
            Screen = paused ? HudScreen.Pause : down ? HudScreen.Recovery : HudScreen.Combat;
            Health = squad.Health;
            MaxHealth = squad.MaxHealth;
            HealthFraction = Fraction(squad.Health, squad.MaxHealth);
            InCover = squad.InCover;
            WeaponKey = WeaponKeyOf(squad.Weapon);
            Magazine = squad.Magazine;
            ReserveUnlimited = !squad.Reserve.HasValue;
            Reserve = squad.Reserve ?? 0;
            IsReloading = squad.IsReloading;
            float halfFov = Math.Clamp(verticalFovDegrees, 1f, 179f) * 0.5f * DegreesToRadians;
            float spread = Math.Clamp(squad.SpreadDegrees, 0f, 89f) * DegreesToRadians;
            ReticleRadius = MathF.Max(_settings.ReticleMinRadius, MathF.Tan(spread) / MathF.Tan(halfFov));
            StreakScore = squad.StreakScore;
            Multiplier = squad.Multiplier;
            ScoreUnrecorded = false; // le serveur du match compte la série
            (ScanAreaFraction, ScanTimeFraction, ScanHint, NoRoom) = (1f, 1f, false, false);
            bool downed = squad.Status == PlayerStatus.Downed;
            RecoveryTitleKey = downed ? TextKey.DownedTitle : TextKey.RecoveryTitle;
            RecoverySeconds = downed ? (int)MathF.Ceiling(MathF.Max(0f, squad.DownedSecondsRemaining)) : 0;
            ReviveProgress = downed ? Math.Clamp(squad.ReviveProgress, 0f, 1f) : 0f;
            LastStreakScore = squad.StreakScore;
            LastStreakUnrecorded = false;
        }
    }
}
