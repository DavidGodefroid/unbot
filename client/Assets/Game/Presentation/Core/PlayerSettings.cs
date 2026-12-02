using System;
using System.Globalization;

namespace Game.Presentation
{
    /// <summary>Main qui tient le téléphone (annexe C : commandes côté pouce, inversées pour les gauchers).</summary>
    public enum Handedness
    {
        Right = 0,
        Left = 1,
    }

    /// <summary>
    /// Réglages du joueur (annexe C, écran Réglages) : volume, haptique, langue, main dominante.
    /// Gardés sur l'appareil en une seule chaîne (<see cref="Serialize"/>), relue avec tolérance :
    /// une valeur absente ou illisible prend sa valeur par défaut.
    /// </summary>
    public sealed class PlayerSettings
    {
        /// <summary>Clé de stockage de la chaîne.</summary>
        public const string StoreKey = "unbot.settings";

        private float _volume = 1f;

        /// <summary>Volume général, de 0 à 1.</summary>
        public float Volume
        {
            get => _volume;
            set => _volume = float.IsNaN(value) ? 1f : Math.Clamp(value, 0f, 1f);
        }

        public bool Haptics { get; set; } = true;

        public LanguagePreference Language { get; set; }

        public Handedness Hand { get; set; }

        /// <summary>Bouton de tir, rechargement, armes et munitions à gauche de l'écran.</summary>
        public bool ControlsOnLeft => Hand == Handedness.Left;

        public static PlayerSettings Parse(string text)
        {
            var settings = new PlayerSettings();
            foreach (string pair in (text ?? string.Empty).Split(';'))
            {
                int equals = pair.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string value = pair.Substring(equals + 1);
                switch (pair.Substring(0, equals))
                {
                    case "volume":
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float volume))
                        {
                            settings.Volume = volume;
                        }

                        break;
                    case "haptics":
                        settings.Haptics = value != "0";
                        break;
                    case "language":
                        settings.Language = value == "fr" ? LanguagePreference.French : value == "en" ? LanguagePreference.English : LanguagePreference.System;
                        break;
                    case "hand":
                        settings.Hand = value == "left" ? Handedness.Left : Handedness.Right;
                        break;
                }
            }

            return settings;
        }

        public string Serialize()
        {
            string language = Language == LanguagePreference.French ? "fr" : Language == LanguagePreference.English ? "en" : "system";
            return "volume=" + Volume.ToString("0.00", CultureInfo.InvariantCulture)
                + ";haptics=" + (Haptics ? "1" : "0")
                + ";language=" + language
                + ";hand=" + (Hand == Handedness.Left ? "left" : "right");
        }
    }
}
