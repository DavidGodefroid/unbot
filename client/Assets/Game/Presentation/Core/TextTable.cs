using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Presentation
{
    /// <summary>Langues de la v1 (annexe C : « textes en français et en anglais »).</summary>
    public enum Language
    {
        French = 0,
        English = 1,
    }

    /// <summary>Clés de traduction. Les vues n'écrivent aucun texte : elles passent une clé à
    /// <see cref="TextTable"/>.</summary>
    public static class TextKey
    {
        public const string AppName = "app.name";
        public const string Loading = "boot.loading";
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
    }

    /// <summary>
    /// Table de traduction minimale, en mémoire. Une clé inconnue est rendue telle quelle, pour se
    /// voir à l'écran. Les textes de l'avertissement de sécurité et des permissions sont un
    /// brouillon tiré de la section 7 de la spec : textes légaux, à valider par l'humain.
    /// </summary>
    public sealed class TextTable
    {
        private static readonly Dictionary<string, string[]> Entries = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [TextKey.AppName] = new[] { "Unbot", "Unbot" },
            [TextKey.Loading] = new[] { "Démarrage…", "Starting…" },
            [TextKey.WarningTitle] = new[] { "Avant de jouer", "Before you play" },
            [TextKey.WarningWatchYourStep] = new[] { "Regardez où vous marchez.", "Watch where you walk." },
            [TextKey.WarningNoDriving] = new[] { "Ne jouez ni en conduisant ni à vélo.", "Do not play while driving or cycling." },
            [TextKey.WarningNoAimingAtPeople] = new[] { "Ne visez pas des inconnus avec insistance.", "Do not keep pointing your phone at strangers." },
            [TextKey.WarningNoTrespassing] = new[] { "N'entrez pas sur une propriété privée.", "Do not enter private property." },
            [TextKey.WarningAccept] = new[] { "J'ai compris", "I understand" },
            [TextKey.PermissionTitle] = new[] { "Caméra", "Camera" },
            [TextKey.PermissionCameraExplain] = new[]
            {
                "Unbot a besoin de la caméra pour placer les robots dans votre environnement. Aucune image n'est enregistrée ni envoyée.",
                "Unbot needs the camera to place robots in your surroundings. No image is recorded or sent.",
            },
            [TextKey.PermissionContinue] = new[] { "Continuer", "Continue" },
            [TextKey.PermissionCameraDenied] = new[]
            {
                "Sans la caméra, le jeu ne peut pas démarrer. Autorisez-la dans les réglages.",
                "The game cannot start without the camera. Allow it in the settings.",
            },
            [TextKey.PermissionOpenSettings] = new[] { "Ouvrir les réglages", "Open settings" },
            [TextKey.ScanTitle] = new[] { "Balayez lentement le sol autour de vous", "Slowly sweep the floor around you" },
            [TextKey.ScanHint] = new[] { "Bougez lentement le téléphone vers le sol et les murs", "Move the phone slowly towards the floor and the walls" },
            [TextKey.HudInCover] = new[] { "À couvert", "In cover" },
            [TextKey.HudFire] = new[] { "Tir", "Fire" },
            [TextKey.HudReload] = new[] { "Recharger", "Reload" },
            [TextKey.HudReloading] = new[] { "Rechargement…", "Reloading…" },
            [TextKey.HudPause] = new[] { "Pause", "Pause" },
            [TextKey.HudAmmo] = new[] { "{0} / {1}", "{0} / {1}" },
            [TextKey.HudUnlimited] = new[] { "∞", "∞" },
            [TextKey.HudMultiplier] = new[] { "×{0}", "×{0}" },
            [TextKey.HudUnrecorded] = new[] { "Hors connexion : score non enregistré", "Offline: score not recorded" },
            [TextKey.HudNoRoom] = new[] { "Espace insuffisant, déplacez-vous", "Not enough room, move around" },
            [TextKey.HudBreakReminder] = new[] { "Vous jouez depuis {0} minutes : pensez à faire une pause.", "You have been playing for {0} minutes: take a break." },
            [TextKey.WeaponPistol] = new[] { "Pistolet", "Pistol" },
            [TextKey.WeaponAssaultRifle] = new[] { "Fusil d'assaut", "Assault rifle" },
            [TextKey.WeaponSniperRifle] = new[] { "Fusil de précision", "Sniper rifle" },
            [TextKey.PauseTitle] = new[] { "Pause", "Paused" },
            [TextKey.PauseResume] = new[] { "Reprendre", "Resume" },
            [TextKey.PauseManual] = new[] { "Jeu en pause.", "Game paused." },
            [TextKey.PauseSpeed] = new[] { "Vous vous déplacez trop vite pour jouer.", "You are moving too fast to play." },
            [TextKey.PauseTrackingLost] = new[] { "Suivi perdu : montrez le sol et les murs au téléphone.", "Tracking lost: point the phone at the floor and the walls." },
            [TextKey.PauseLowLight] = new[] { "Il fait trop sombre pour jouer ici.", "It is too dark to play here." },
            [TextKey.RecoveryTitle] = new[] { "Hors de combat", "Out of action" },
            [TextKey.RecoveryCountdown] = new[] { "Reprise dans {0} s", "Back in {0} s" },
            [TextKey.RecoveryScore] = new[] { "Score de la série : {0}", "Streak score: {0}" },
        };

        public TextTable(Language language)
        {
            Language = language;
        }

        public Language Language { get; }

        /// <summary>Toutes les clés connues, pour les tests.</summary>
        public static IEnumerable<string> Keys => Entries.Keys;

        /// <summary>Texte de la clé dans la langue de la table, ou la clé elle-même si elle est inconnue.</summary>
        public string Get(string key)
        {
            return key != null && Entries.TryGetValue(key, out string[] texts) ? texts[(int)Language] : key ?? string.Empty;
        }

        /// <summary>Texte de la clé, avec des arguments déjà mis en forme par <see cref="Number"/>
        /// ou <see cref="OneDecimal"/>.</summary>
        public string Format(string key, params object[] arguments)
        {
            return string.Format(CultureInfo.InvariantCulture, Get(key), arguments);
        }

        public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Un chiffre après la virgule : virgule en français, point en anglais.</summary>
        public string OneDecimal(float value)
        {
            string text = value.ToString("0.0", CultureInfo.InvariantCulture);
            return Language == Language.French ? text.Replace('.', ',') : text;
        }
    }
}
