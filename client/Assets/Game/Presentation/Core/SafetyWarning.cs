using System;
using System.Text;

namespace Game.Presentation
{
    /// <summary>
    /// Écran d'avertissement de sécurité (spec, section 7 ; annexe C, écran « Avertissement ») :
    /// les quatre règles, dans l'ordre de la spec. BROUILLON : le texte est à valider par l'humain,
    /// et l'écran l'affiche (<see cref="TextKey.LegalDraft"/>).
    /// <para>Versionnage : l'écran revient après chaque mise à jour de l'application ET quand
    /// <see cref="Version"/> change. Toute modification d'un texte de l'avertissement, en français
    /// ou en anglais, impose de changer <see cref="Version"/> : un test compare l'empreinte des
    /// textes à celle enregistrée pour la version courante.</para>
    /// </summary>
    public static class SafetyWarning
    {
        /// <summary>Version du contenu de l'avertissement.</summary>
        public const string Version = "1";

        /// <summary>Les règles, dans l'ordre de la section 7 : regarder où l'on marche, ni voiture
        /// ni vélo, ne pas viser des inconnus avec insistance, pas de propriété privée.</summary>
        public static readonly string[] RuleKeys =
        {
            TextKey.WarningWatchYourStep,
            TextKey.WarningNoDriving,
            TextKey.WarningNoAimingAtPeople,
            TextKey.WarningNoTrespassing,
        };

        /// <summary>Vrai tant que les textes n'ont pas été validés par l'humain : la mention
        /// « brouillon » est affichée.</summary>
        public const bool IsDraft = true;

        /// <summary>Texte complet de l'écran : titre, règles, mention de brouillon.</summary>
        public static string Text(TextTable texts)
        {
            _ = texts ?? throw new ArgumentNullException(nameof(texts));
            var builder = new StringBuilder(texts.Require(TextKey.WarningTitle)).Append('\n');
            foreach (string key in RuleKeys)
            {
                builder.Append('\n').Append(texts.Require(key));
            }

            if (IsDraft)
            {
                builder.Append("\n\n").Append(texts.Require(TextKey.LegalDraft));
            }

            return builder.ToString();
        }

        /// <summary>Empreinte FNV-1a sur 64 bits (en hexadécimal) des textes de
        /// l'avertissement dans les deux langues, bouton compris, encodés en UTF-8.</summary>
        public static string ContentHash()
        {
            var all = new StringBuilder();
            foreach (Language language in new[] { Language.French, Language.English })
            {
                var texts = new TextTable(language);
                all.Append(Text(texts)).Append('\u0001').Append(texts.Require(TextKey.WarningAccept)).Append('\u0002');
            }

            ulong hash = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(all.ToString()))
            {
                hash = unchecked((hash ^ b) * 1099511628211UL);
            }

            return Convert.ToString(unchecked((long)hash), 16);
        }
    }
}
