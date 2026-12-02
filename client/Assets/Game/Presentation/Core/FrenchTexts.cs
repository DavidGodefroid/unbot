using System;
using System.Collections.Generic;

namespace Game.Presentation
{
    /// <summary>
    /// Textes français. BROUILLON JURIDIQUE : l'avertissement de sécurité, les permissions et la
    /// confidentialité reprennent la section 7 de la spec et <c>docs/privacy.md</c> ; ils restent à
    /// valider par l'humain (<see cref="TextKey"/> des familles <c>warning.</c>, <c>permission.</c>,
    /// <c>privacy.</c>).
    /// </summary>
    public static class FrenchTexts
    {
        public static readonly IReadOnlyDictionary<string, string> Entries = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TextKey.WarningTitle] = "Avant de jouer",
            [TextKey.WarningWatchYourStep] = "Regardez où vous marchez.",
            [TextKey.WarningNoDriving] = "Ne jouez ni en conduisant ni à vélo.",
            [TextKey.WarningNoAimingAtPeople] = "Ne visez pas des inconnus avec insistance.",
            [TextKey.WarningNoTrespassing] = "N'entrez pas sur une propriété privée.",
            [TextKey.WarningAccept] = "J'ai compris",
            [TextKey.PermissionTitle] = "Caméra",
            [TextKey.PermissionCameraExplain] = "Unbot a besoin de la caméra pour placer les robots dans votre environnement. Aucune image n'est enregistrée ni envoyée.",
            [TextKey.PermissionContinue] = "Continuer",
            [TextKey.PermissionCameraDenied] = "Sans la caméra, le jeu ne peut pas démarrer. Autorisez-la dans les réglages.",
            [TextKey.PermissionOpenSettings] = "Ouvrir les réglages",
            [TextKey.ScanTitle] = "Balayez lentement le sol autour de vous",
            [TextKey.ScanHint] = "Bougez lentement le téléphone vers le sol et les murs",
            [TextKey.HudInCover] = "À couvert",
            [TextKey.HudFire] = "Tir",
            [TextKey.HudReload] = "Recharger",
            [TextKey.HudReloading] = "Rechargement…",
            [TextKey.HudPause] = "Pause",
            [TextKey.HudAmmo] = "{0} / {1}",
            [TextKey.HudUnlimited] = "∞",
            [TextKey.HudMultiplier] = "×{0}",
            [TextKey.HudUnrecorded] = "Hors connexion : score non enregistré",
            [TextKey.HudNoRoom] = "Espace insuffisant, déplacez-vous",
            [TextKey.HudBreakReminder] = "Vous jouez depuis {0} minutes : pensez à faire une pause.",
            [TextKey.WeaponPistol] = "Pistolet",
            [TextKey.WeaponAssaultRifle] = "Fusil d'assaut",
            [TextKey.WeaponSniperRifle] = "Fusil de précision",
            [TextKey.PauseTitle] = "Pause",
            [TextKey.PauseResume] = "Reprendre",
            [TextKey.PauseManual] = "Jeu en pause.",
            [TextKey.PauseSpeed] = "Vous vous déplacez trop vite pour jouer.",
            [TextKey.PauseTrackingLost] = "Suivi perdu : montrez le sol et les murs au téléphone.",
            [TextKey.PauseLowLight] = "Il fait trop sombre pour jouer ici.",
            [TextKey.RecoveryTitle] = "Hors de combat",
            [TextKey.RecoveryCountdown] = "Reprise dans {0} s",
            [TextKey.RecoveryScore] = "Score de la série : {0}",
            [TextKey.ToastLevelUp] = "Niveau {0} !",
            [TextKey.ToastWeaponUnlocked] = "Arme débloquée : {0}",
            [TextKey.ToastMedkit] = "Trousse de soin : vie rendue",
            [TextKey.ToastAmmo] = "Munitions",
            [TextKey.ToastWeaponLoaned] = "{0} prêté, {1} munitions",
            [TextKey.RobotScout] = "Éclaireur",
            [TextKey.RobotSoldier] = "Soldat",
            [TextKey.RobotBrute] = "Brute",
            [TextKey.RobotMarksman] = "Tireur d'élite",
            [TextKey.ProfileTitle] = "Profil",
            [TextKey.LeaderboardsTitle] = "Classements",
            [TextKey.ZoneTitle] = "Zone",
            [TextKey.ZoneThreat] = "Menace de la zone : {0} sur 5. Elle change toutes les 30 minutes.",
            [TextKey.ZoneFixedThreat] = "Localisation désactivée : menace fixe de {0} sur 5, sans effet de zone.",
            [TextKey.ZoneUnknown] = "Menace de la zone inconnue (hors connexion).",
            [TextKey.SquadTitle] = "Escouade",
            [TextKey.SettingsTitle] = "Réglages",
            [TextKey.SettingsLanguageSystem] = "Langue du téléphone",
            [TextKey.SettingsLanguageFrench] = "Français",
            [TextKey.SettingsLanguageEnglish] = "English",
            [TextKey.SettingsHandRight] = "Droitier",
            [TextKey.SettingsHandLeft] = "Gaucher",
            [TextKey.AccountTitle] = "Compte",
            [TextKey.DeleteTitle] = "Supprimer le compte",
            [TextKey.PrivacyTitle] = "Confidentialité",
            [TextKey.CreditsTitle] = "Licences",
            [TextKey.LeaderboardsWeekly] = "Cette semaine",
            [TextKey.LeaderboardsBestStreak] = "Meilleure série",
            [TextKey.ScreenLoading] = "Chargement…",
            [TextKey.ScreenOffline] = "Hors connexion : valeurs de cet appareil, non confirmées.",
            [TextKey.ScreenFailed] = "Chargement impossible. Réessayez plus tard.",
            [TextKey.AppName] = "Unbot",
            [TextKey.BootConnecting] = "Connexion au serveur…",
            [TextKey.BootServerUnreachable] = "Serveur injoignable. Vous pouvez jouer hors connexion : le score ne sera pas enregistré.",
            [TextKey.BootUpdateRequired] = "Une nouvelle version de l'application est nécessaire pour jouer en ligne.",
        };
    }
}
