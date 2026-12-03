using System;
using System.Collections.Generic;

namespace Game.Presentation
{
    /// <summary>Écrans de menu de l'annexe C, ouverts par-dessus l'écran de pause.</summary>
    public enum ScreenId
    {
        /// <summary>Aucun menu : l'écran de pause (ou le combat) est visible.</summary>
        None = 0,
        Profile,
        Leaderboards,

        /// <summary>Cellule et niveau de menace (section 2, « Monde permanent ») : pas de carte du monde, hors v1.</summary>
        Zone,

        /// <summary>Escouade : point d'entrée « bientôt » tant que le lot #22 n'a rien livré.</summary>
        Squad,
        Settings,

        /// <summary>Compte : lier, exporter, supprimer (réglages).</summary>
        Account,

        /// <summary>Confirmation de la suppression du compte.</summary>
        DeleteAccount,
        Privacy,
        Credits,
    }

    /// <summary>
    /// Navigation pure entre les écrans de menu. Chaque écran a un parent fixe : on n'ouvre un
    /// écran que depuis son parent, et Retour ramène au parent. Le flux de l'application n'autorise
    /// l'ouverture qu'en pause, après l'avertissement et les permissions (<c>AppScreens</c>).
    /// </summary>
    public sealed class ScreenNavigator
    {
        private static readonly Dictionary<ScreenId, ScreenId> Parents = new Dictionary<ScreenId, ScreenId>
        {
            [ScreenId.Profile] = ScreenId.None,
            [ScreenId.Leaderboards] = ScreenId.None,
            [ScreenId.Zone] = ScreenId.None,
            [ScreenId.Squad] = ScreenId.None,
            [ScreenId.Settings] = ScreenId.None,
            [ScreenId.Account] = ScreenId.Settings,
            [ScreenId.Privacy] = ScreenId.Settings,
            [ScreenId.Credits] = ScreenId.Settings,
            [ScreenId.DeleteAccount] = ScreenId.Account,
        };

        public ScreenId Current { get; private set; }

        /// <summary>Vrai au niveau D (ADR 0016, point 9) : l'écran Escouade ne s'ouvre pas.</summary>
        public bool SquadUnavailable { get; set; }

        public event Action<ScreenId> Changed;

        /// <summary>Parent de l'écran : celui d'où il s'ouvre et où Retour ramène.</summary>
        public static ScreenId ParentOf(ScreenId screen)
        {
            return Parents.TryGetValue(screen, out ScreenId parent) ? parent : ScreenId.None;
        }

        /// <summary>Clé du titre de l'écran.</summary>
        public static string TitleKeyOf(ScreenId screen)
        {
            switch (screen)
            {
                case ScreenId.Profile: return TextKey.ProfileTitle;
                case ScreenId.Leaderboards: return TextKey.LeaderboardsTitle;
                case ScreenId.Zone: return TextKey.ZoneTitle;
                case ScreenId.Squad: return TextKey.SquadTitle;
                case ScreenId.Settings: return TextKey.SettingsTitle;
                case ScreenId.Account: return TextKey.AccountTitle;
                case ScreenId.DeleteAccount: return TextKey.DeleteTitle;
                case ScreenId.Privacy: return TextKey.PrivacyTitle;
                case ScreenId.Credits: return TextKey.CreditsTitle;
                default: return TextKey.PauseTitle;
            }
        }

        /// <summary>Vrai si <paramref name="screen"/> s'ouvre depuis l'écran courant.</summary>
        public bool CanOpen(ScreenId screen)
        {
            return screen != ScreenId.None && !(SquadUnavailable && screen == ScreenId.Squad) && Parents.TryGetValue(screen, out ScreenId parent) && parent == Current;
        }

        /// <summary>Ouvre l'écran ; rend faux, sans rien changer, s'il ne s'ouvre pas d'ici.</summary>
        public bool Open(ScreenId screen)
        {
            if (!CanOpen(screen))
            {
                return false;
            }

            MoveTo(screen);
            return true;
        }

        /// <summary>Retour : l'écran parent ; sans effet sans menu ouvert.</summary>
        public void Back()
        {
            if (Current != ScreenId.None)
            {
                MoveTo(ParentOf(Current));
            }
        }

        /// <summary>Ferme tous les menus (reprise du jeu, mort, compte supprimé).</summary>
        public void CloseAll()
        {
            if (Current != ScreenId.None)
            {
                MoveTo(ScreenId.None);
            }
        }

        private void MoveTo(ScreenId screen)
        {
            Current = screen;
            Changed?.Invoke(screen);
        }
    }
}
