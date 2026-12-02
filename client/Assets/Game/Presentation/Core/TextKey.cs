namespace Game.Presentation
{
    /// <summary>Clés de traduction. Les vues n'écrivent aucun texte : elles passent une clé à
    /// <see cref="TextTable"/>. Chaque clé a un texte dans <see cref="FrenchTexts"/> et
    /// <see cref="EnglishTexts"/>, et sert quelque part dans le code (tests de complétude).</summary>
    public static class TextKey
    {
        public const string WarningTitle = "warning.title";
        public const string WarningWatchYourStep = "warning.rule.step";
        public const string WarningNoDriving = "warning.rule.driving";
        public const string WarningNoAimingAtPeople = "warning.rule.people";
        public const string WarningNoTrespassing = "warning.rule.property";
        public const string WarningAccept = "warning.accept";
        public const string PermissionTitle = "permission.title";
        public const string PermissionCameraExplain = "permission.camera.explain";
        public const string PermissionContinue = "permission.continue";
        public const string PermissionCameraDenied = "permission.camera.denied";
        public const string PermissionOpenSettings = "permission.settings";
        public const string ScanTitle = "scan.title";
        public const string ScanHint = "scan.hint";
        public const string HudInCover = "hud.cover";
        public const string HudFire = "hud.fire";
        public const string HudReload = "hud.reload";
        public const string HudReloading = "hud.reloading";
        public const string HudPause = "hud.pause";
        public const string HudAmmo = "hud.ammo";
        public const string HudUnlimited = "hud.ammo.unlimited";
        public const string HudMultiplier = "hud.multiplier";
        public const string HudUnrecorded = "hud.unrecorded";
        public const string HudNoRoom = "hud.no_room";
        public const string HudBreakReminder = "hud.break";
        public const string WeaponPistol = "weapon.pistol";
        public const string WeaponAssaultRifle = "weapon.assault_rifle";
        public const string WeaponSniperRifle = "weapon.sniper_rifle";
        public const string PauseTitle = "pause.title";
        public const string PauseResume = "pause.resume";
        public const string PauseManual = "pause.reason.manual";
        public const string PauseSpeed = "pause.reason.speed";
        public const string PauseTrackingLost = "pause.reason.tracking";
        public const string PauseLowLight = "pause.reason.light";
        public const string RecoveryTitle = "recovery.title";
        public const string RecoveryCountdown = "recovery.countdown";
        public const string RecoveryScore = "recovery.score";
        public const string ToastLevelUp = "toast.level_up";
        public const string ToastWeaponUnlocked = "toast.weapon_unlocked";
        public const string ToastMedkit = "toast.medkit";
        public const string ToastAmmo = "toast.ammo";
        public const string ToastWeaponLoaned = "toast.weapon_loaned";
        public const string RobotScout = "robot.scout";
        public const string RobotSoldier = "robot.soldier";
        public const string RobotBrute = "robot.brute";
        public const string RobotMarksman = "robot.marksman";
        public const string ProfileTitle = "profile.title";
        public const string LeaderboardsTitle = "leaderboards.title";
        public const string ZoneTitle = "zone.title";
        public const string ZoneThreat = "zone.threat";
        public const string ZoneFixedThreat = "zone.threat.fixed";
        public const string ZoneUnknown = "zone.threat.unknown";
        public const string SquadTitle = "squad.title";
        public const string SettingsTitle = "settings.title";
        public const string SettingsLanguageSystem = "settings.language.system";
        public const string SettingsLanguageFrench = "settings.language.french";
        public const string SettingsLanguageEnglish = "settings.language.english";
        public const string SettingsHandRight = "settings.hand.right";
        public const string SettingsHandLeft = "settings.hand.left";
        public const string AccountTitle = "account.title";
        public const string DeleteTitle = "account.delete.title";
        public const string PrivacyTitle = "privacy.title";
        public const string CreditsTitle = "credits.title";
        public const string LeaderboardsWeekly = "leaderboards.weekly";
        public const string LeaderboardsBestStreak = "leaderboards.best_streak";
        public const string ScreenLoading = "screen.loading";
        public const string ScreenOffline = "screen.offline";
        public const string ScreenFailed = "screen.failed";
        public const string AppName = "app.name";
        public const string BootConnecting = "boot.connecting";
        public const string BootServerUnreachable = "boot.unreachable";
        public const string BootUpdateRequired = "boot.update";
        public const string AccountLinked = "account.linked";
        public const string AccountExported = "account.exported";
        public const string AccountDeleted = "account.deleted";
        public const string AccountOffline = "account.offline";
        public const string AccountUnavailable = "account.unavailable";
        public const string AccountAlreadyLinked = "account.already_linked";
        public const string AccountFailed = "account.failed";
    }
}
