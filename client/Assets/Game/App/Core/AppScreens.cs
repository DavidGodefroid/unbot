using System;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Les écrans de menu dans le flux de l'application. En jeu, ils s'ouvrent depuis l'écran de pause
    /// (annexe C : la pause mène aux réglages) et se ferment tous quand la pause cesse. Sans session
    /// de jeu (avertissement, permissions, caméra refusée, connexion, compte supprimé), seuls Réglages
    /// et ses enfants (Compte, Confidentialité, Licences) sont atteignables (ADR 0009 point 2) : ils
    /// n'appellent pas le réseau, sauf l'export et la suppression, que <see cref="DeferredAccountService"/>
    /// retient jusqu'à l'avertissement accepté. Pas de menu de partie : le monde reste permanent (section 1).
    /// </summary>
    public sealed class AppScreens
    {
        private readonly AppRuntime _runtime;

        public AppScreens(AppRuntime runtime, ScreenNavigator navigator = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            Navigator = navigator ?? new ScreenNavigator();
        }

        public ScreenNavigator Navigator { get; }

        public ScreenId Current => Navigator.Current;

        /// <summary>Consentement donné, session en cours et en pause (celle du solo, ou celle de l'escouade
        /// pendant une escouade) : tous les menus.</summary>
        public bool MenusAllowed
        {
            get
            {
                GameSession session = _runtime.Session;
                return _runtime.Flow.Stage == AppStage.Playing && _runtime.Flow.Consent != null
                    && session != null && (SquadPlaying() ? SquadPaused() : session.Hud.Screen == HudScreen.Pause);
            }
        }

        /// <summary>Une escouade remplace le jeu solo : sa pause, et non celle du solo figé, ouvre les menus.</summary>
        public Func<bool> SquadPlaying { get; set; } = () => false;

        /// <summary>Pause (du joueur ou de sécurité) de l'escouade en cours.</summary>
        public Func<bool> SquadPaused { get; set; } = () => false;

        /// <summary>Réglages et ses enfants : atteignables aussi sans session.</summary>
        public static bool IsSettingsScreen(ScreenId screen)
        {
            return screen == ScreenId.Settings || ScreenNavigator.ParentOf(screen) == ScreenId.Settings
                || ScreenNavigator.ParentOf(ScreenNavigator.ParentOf(screen)) == ScreenId.Settings;
        }

        /// <summary>Une escouade se crée, se rejoint ou est en cours : l'écran Escouade reste ouvert
        /// pendant le combat (QR de l'hôte, alignement de l'invité, lien profond reçu en jeu).</summary>
        public Func<bool> SquadInProgress { get; set; } = () => false;

        /// <summary>L'écran peut être affiché maintenant (sans regarder d'où il s'ouvre).</summary>
        public bool Allowed(ScreenId screen) => MenusAllowed || (_runtime.Session == null && IsSettingsScreen(screen))
            || (screen == ScreenId.Squad && _runtime.Session != null && SquadInProgress());

        /// <summary>Ouvre l'écran s'il est atteignable d'ici ; rend faux sinon.</summary>
        public bool Open(ScreenId screen) => Allowed(screen) && Navigator.Open(screen);

        public void Back() => Navigator.Back();

        /// <summary>À chaque image : un menu qui n'est plus permis (reprise du jeu, session lancée) se
        /// ferme ; compte supprimé, l'écran de suppression reste, avec son seul bouton « Recommencer ».</summary>
        public void Update()
        {
            if (Current != ScreenId.None && !Allowed(Current))
            {
                Navigator.CloseAll();
            }

            if (_runtime.AccountDeleted && Current == ScreenId.None)
            {
                Navigator.Open(ScreenId.Settings);
                Navigator.Open(ScreenId.Account);
                Navigator.Open(ScreenId.DeleteAccount);
            }
        }
    }

    /// <summary>Sortie des sons et de l'haptique en attendant les assets du lot #13 : rien n'est joué.</summary>
    public sealed class SilentFeedbackOutput : IFeedbackOutput
    {
        public void Play(in FeedbackCue cue)
        {
        }
    }
}
