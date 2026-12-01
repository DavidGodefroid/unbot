namespace Game.Core.Balance
{
    /// <summary>Intervalle fermé de réels (distances en mètres, durées en secondes).</summary>
    public sealed class FloatRange
    {
        internal FloatRange(BalanceNode node)
        {
            Min = node.Float("min");
            Max = node.Float("max");
        }

        public float Min { get; }

        public float Max { get; }
    }

    /// <summary><c>balance/player.json</c> : vie, mort, série, escouade.</summary>
    public sealed class PlayerConfig
    {
        internal PlayerConfig(BalanceNode root)
        {
            MaxHealth = root.Int("max_health");
            BalanceNode regen = root.Object("regen");
            RegenDelaySeconds = regen.Float("delay_s");
            RegenRatePerSecond = regen.Float("rate_per_s");
            RegenCap = regen.Int("cap");
            SoloRecoverySeconds = root.Float("solo_recovery_s");
            DownedDurationSeconds = root.Float("downed_duration_s");
            BalanceNode revive = root.Object("revive");
            ReviveHoldSeconds = revive.Float("hold_s");
            ReviveRadiusMeters = revive.Float("radius_m");
            ReviveHealth = revive.Int("health");
            BalanceNode streak = root.Object("streak");
            StreakBonusPerKill = streak.Float("bonus_per_kill");
            StreakMaxMultiplier = streak.Float("max_multiplier");
            AssistBonus = root.Float("assist_bonus");
            BalanceNode squad = root.Object("squad");
            SquadMinPlayers = squad.Int("min_players");
            SquadMaxPlayers = squad.Int("max_players");
            SquadRadiusMeters = squad.Float("radius_m");
        }

        public int MaxHealth { get; }

        /// <summary>Temps sans dégât avant que la vie remonte.</summary>
        public float RegenDelaySeconds { get; }

        public float RegenRatePerSecond { get; }

        /// <summary>Vie au-delà de laquelle la régénération s'arrête.</summary>
        public int RegenCap { get; }

        public float SoloRecoverySeconds { get; }

        public float DownedDurationSeconds { get; }

        public float ReviveHoldSeconds { get; }

        public float ReviveRadiusMeters { get; }

        /// <summary>Vie rendue au joueur relevé (ADR 0002).</summary>
        public int ReviveHealth { get; }

        /// <summary>Part ajoutée au multiplicateur par robot détruit (0,1 = +10 %).</summary>
        public float StreakBonusPerKill { get; }

        public float StreakMaxMultiplier { get; }

        /// <summary>Part des points de kill versée aux coéquipiers.</summary>
        public float AssistBonus { get; }

        public int SquadMinPlayers { get; }

        public int SquadMaxPlayers { get; }

        public float SquadRadiusMeters { get; }
    }

    /// <summary><c>balance/safety.json</c> : garde-fous de la section 7.</summary>
    public sealed class SafetyConfig
    {
        internal SafetyConfig(BalanceNode root)
        {
            BalanceNode speedPause = root.Object("speed_pause");
            SpeedPauseKmh = speedPause.Float("speed_kmh");
            SpeedPauseDurationSeconds = speedPause.Float("duration_s");
            BreakReminderMinutes = root.Int("break_reminder_minutes");
            SpeakerVolumeFactor = root.Float("speaker_volume_factor");
            MaxRobotsOnScreen = root.Int("max_robots_on_screen");
        }

        public float SpeedPauseKmh { get; }

        public float SpeedPauseDurationSeconds { get; }

        public int BreakReminderMinutes { get; }

        public float SpeakerVolumeFactor { get; }

        public int MaxRobotsOnScreen { get; }
    }

    /// <summary><c>balance/progression.json</c> : expérience, classements, vraisemblance.</summary>
    public sealed class ProgressionConfig
    {
        internal ProgressionConfig(BalanceNode root)
        {
            XpPerPoint = root.Float("xp_per_point");
            XpPerLevelFactor = root.Int("xp_per_level_factor");
            MaxLevel = root.Int("max_level");
            WeeklyResetCronUtc = root.Object("leaderboards").Text("weekly_reset_cron_utc");
            BalanceNode plausibility = root.Object("plausibility");
            EncounterTtlMinutes = plausibility.Int("encounter_ttl_minutes");
            MaxRequestsPerHour = plausibility.Int("max_requests_per_hour");
            FailuresBeforeExclusion = plausibility.Int("failures_before_exclusion");
            FailureWindowHours = plausibility.Int("failure_window_hours");
            CellRetentionHours = plausibility.Int("cell_retention_hours");
            CellStateRetentionDays = plausibility.Int("cell_state_retention_days");
        }

        public float XpPerPoint { get; }

        /// <summary>Passer du niveau n au niveau n+1 demande <c>XpPerLevelFactor × n</c> points d'expérience.</summary>
        public int XpPerLevelFactor { get; }

        public int MaxLevel { get; }

        public string WeeklyResetCronUtc { get; }

        public int EncounterTtlMinutes { get; }

        public int MaxRequestsPerHour { get; }

        public int FailuresBeforeExclusion { get; }

        public int FailureWindowHours { get; }

        public int CellRetentionHours { get; }

        public int CellStateRetentionDays { get; }
    }
}
