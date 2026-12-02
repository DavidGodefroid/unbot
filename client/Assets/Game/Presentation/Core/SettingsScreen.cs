using System;

namespace Game.Presentation
{
    /// <summary>
    /// Écran Réglages (annexe C) : volume, haptique, langue, main dominante. Chaque changement est
    /// gardé aussitôt par <c>save</c> (chaîne de <see cref="PlayerSettings.Serialize"/>). Le compte,
    /// la confidentialité et les licences sont des écrans enfants (<see cref="ScreenNavigator"/>).
    /// </summary>
    public sealed class SettingsScreen
    {
        /// <summary>Pas du volume, en fraction.</summary>
        public const float VolumeStep = 0.1f;

        private readonly Action<string> _save;

        public SettingsScreen(PlayerSettings settings, Action<string> save)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _save = save ?? throw new ArgumentNullException(nameof(save));
        }

        public PlayerSettings Settings { get; }

        /// <summary>La langue affichée a changé : les vues refont leurs textes.</summary>
        public event Action<LanguagePreference> LanguageChanged;

        /// <summary>La main dominante a changé : le HUD replace ses commandes.</summary>
        public event Action<Handedness> HandChanged;

        /// <summary>Volume en pour cent, pour l'affichage.</summary>
        public int VolumePercent => (int)MathF.Round(Settings.Volume * 100f);

        public static string LanguageKeyOf(LanguagePreference language)
        {
            return language == LanguagePreference.French ? TextKey.SettingsLanguageFrench
                : language == LanguagePreference.English ? TextKey.SettingsLanguageEnglish
                : TextKey.SettingsLanguageSystem;
        }

        public static string HandKeyOf(Handedness hand) => hand == Handedness.Left ? TextKey.SettingsHandLeft : TextKey.SettingsHandRight;

        public void SetVolume(float volume)
        {
            Settings.Volume = MathF.Round(volume / VolumeStep) * VolumeStep;
            Save();
        }

        public void ToggleHaptics()
        {
            Settings.Haptics = !Settings.Haptics;
            Save();
        }

        /// <summary>Système → français → anglais → système.</summary>
        public void NextLanguage()
        {
            Settings.Language = Settings.Language == LanguagePreference.System ? LanguagePreference.French
                : Settings.Language == LanguagePreference.French ? LanguagePreference.English
                : LanguagePreference.System;
            Save();
            LanguageChanged?.Invoke(Settings.Language);
        }

        public void ToggleHand()
        {
            Settings.Hand = Settings.Hand == Handedness.Right ? Handedness.Left : Handedness.Right;
            Save();
            HandChanged?.Invoke(Settings.Hand);
        }

        private void Save() => _save(Settings.Serialize());
    }
}
