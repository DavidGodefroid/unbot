using System;
using System.Collections.Generic;

namespace Game.Presentation
{
    /// <summary>
    /// Textes anglais, langue de repli. BROUILLON JURIDIQUE : mêmes réserves que
    /// <see cref="FrenchTexts"/> pour l'avertissement, les permissions et la confidentialité.
    /// </summary>
    public static class EnglishTexts
    {
        public static readonly IReadOnlyDictionary<string, string> Entries = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TextKey.WarningTitle] = "Before you play",
            [TextKey.WarningWatchYourStep] = "Watch where you walk.",
            [TextKey.WarningNoDriving] = "Do not play while driving or cycling.",
            [TextKey.WarningNoAimingAtPeople] = "Do not keep pointing your phone at strangers.",
            [TextKey.WarningNoTrespassing] = "Do not enter private property.",
            [TextKey.WarningAccept] = "I understand",
            [TextKey.PermissionTitle] = "Camera",
            [TextKey.PermissionCameraExplain] = "Unbot needs the camera to place robots in your surroundings. No image is recorded or sent.",
            [TextKey.PermissionContinue] = "Continue",
            [TextKey.PermissionCameraDenied] = "The game cannot start without the camera. Allow it in the settings.",
            [TextKey.PermissionOpenSettings] = "Open settings",
            [TextKey.ScanTitle] = "Slowly sweep the floor around you",
            [TextKey.ScanHint] = "Move the phone slowly towards the floor and the walls",
            [TextKey.HudInCover] = "In cover",
            [TextKey.HudFire] = "Fire",
            [TextKey.HudReload] = "Reload",
            [TextKey.HudReloading] = "Reloading…",
            [TextKey.HudPause] = "Pause",
            [TextKey.HudAmmo] = "{0} / {1}",
            [TextKey.HudUnlimited] = "∞",
            [TextKey.HudMultiplier] = "×{0}",
            [TextKey.HudUnrecorded] = "Offline: score not recorded",
            [TextKey.HudNoRoom] = "Not enough room, move around",
            [TextKey.HudBreakReminder] = "You have been playing for {0} minutes: take a break.",
            [TextKey.WeaponPistol] = "Pistol",
            [TextKey.WeaponAssaultRifle] = "Assault rifle",
            [TextKey.WeaponSniperRifle] = "Sniper rifle",
            [TextKey.PauseTitle] = "Paused",
            [TextKey.PauseResume] = "Resume",
            [TextKey.PauseManual] = "Game paused.",
            [TextKey.PauseSpeed] = "You are moving too fast to play.",
            [TextKey.PauseTrackingLost] = "Tracking lost: point the phone at the floor and the walls.",
            [TextKey.PauseLowLight] = "It is too dark to play here.",
            [TextKey.RecoveryTitle] = "Out of action",
            [TextKey.RecoveryCountdown] = "Back in {0} s",
            [TextKey.RecoveryScore] = "Streak score: {0}",
            [TextKey.ToastLevelUp] = "Level {0}!",
            [TextKey.ToastWeaponUnlocked] = "Weapon unlocked: {0}",
            [TextKey.ToastMedkit] = "Medkit: health restored",
            [TextKey.ToastAmmo] = "Ammo",
            [TextKey.ToastWeaponLoaned] = "{0} on loan, {1} rounds",
            [TextKey.RobotScout] = "Scout",
            [TextKey.RobotSoldier] = "Soldier",
            [TextKey.RobotBrute] = "Brute",
            [TextKey.RobotMarksman] = "Marksman",
            [TextKey.ProfileTitle] = "Profile",
            [TextKey.LeaderboardsTitle] = "Leaderboards",
            [TextKey.ZoneTitle] = "Area",
            [TextKey.ZoneThreat] = "Threat in this area: {0} out of 5. It changes every 30 minutes.",
            [TextKey.ZoneFixedThreat] = "Location turned off: fixed threat of {0} out of 5, no area effect.",
            [TextKey.ZoneUnknown] = "Threat in this area unknown (offline).",
            [TextKey.SquadTitle] = "Squad",
            [TextKey.SettingsTitle] = "Settings",
            [TextKey.SettingsLanguageSystem] = "Phone language",
            [TextKey.SettingsLanguageFrench] = "Français",
            [TextKey.SettingsLanguageEnglish] = "English",
            [TextKey.SettingsHandRight] = "Right-handed",
            [TextKey.SettingsHandLeft] = "Left-handed",
            [TextKey.AccountTitle] = "Account",
            [TextKey.DeleteTitle] = "Delete account",
            [TextKey.PrivacyTitle] = "Privacy",
            [TextKey.CreditsTitle] = "Licences",
            [TextKey.LeaderboardsWeekly] = "This week",
            [TextKey.LeaderboardsBestStreak] = "Best streak",
            [TextKey.ScreenLoading] = "Loading…",
            [TextKey.ScreenOffline] = "Offline: values from this device, not confirmed.",
            [TextKey.ScreenFailed] = "Could not load. Try again later.",
        };
    }
}
