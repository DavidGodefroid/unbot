using System;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Les écrans de menu dans le flux de l'application : aucun n'est atteignable avant
    /// l'avertissement et les permissions (pas de <see cref="Consent"/>, pas de session), ni en
    /// combat. Ils s'ouvrent depuis l'écran de pause (annexe C : la pause mène aux réglages) et se
    /// ferment tous quand la pause cesse. Pas de menu de partie : le monde reste permanent (section 1).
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

        /// <summary>Consentement donné, session en cours et en pause.</summary>
        public bool MenusAllowed
        {
            get
            {
                GameSession session = _runtime.Session;
                return _runtime.Flow.Stage == AppStage.Playing && _runtime.Flow.Consent != null
                    && session != null && session.Hud.Screen == HudScreen.Pause;
            }
        }

        /// <summary>Ouvre l'écran s'il est atteignable d'ici ; rend faux sinon.</summary>
        public bool Open(ScreenId screen) => MenusAllowed && Navigator.Open(screen);

        public void Back() => Navigator.Back();

        /// <summary>À chaque image, après la session : hors pause, plus aucun menu.</summary>
        public void Update()
        {
            if (!MenusAllowed)
            {
                Navigator.CloseAll();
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
