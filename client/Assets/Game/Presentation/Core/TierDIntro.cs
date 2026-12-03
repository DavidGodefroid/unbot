using System;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>
    /// Écran de premier lancement du niveau D (ADR 0016, point 11) : ce que le mode simplifié retire
    /// (couverture, occlusion, déplacement, escouade, classements). Il ne s'affiche qu'au niveau D,
    /// une seule fois par appareil. Le niveau n'est connu qu'après le consentement (ADR 0016, point 1),
    /// donc toujours après l'avertissement de sécurité. L'appli construit ce modèle avec ce qu'elle a
    /// mémorisé (sa propre clé de stockage, distincte de celle du message du niveau C) et le mémorise
    /// à <see cref="Seen"/>. Le message du niveau C (<see cref="TextKey.TierLimited"/>) n'est pas concerné.
    /// </summary>
    public sealed class TierDIntro
    {
        /// <param name="tier">Niveau d'appareil retenu pour cette session.</param>
        /// <param name="alreadySeen">L'écran a déjà été vu sur cet appareil.</param>
        public TierDIntro(DeviceTier tier, bool alreadySeen)
        {
            Visible = tier == DeviceTier.D && !alreadySeen;
        }

        /// <summary>Émis une fois, quand le joueur ferme l'écran : l'appli le mémorise.</summary>
        public event Action Seen;

        /// <summary>L'écran est affiché, par-dessus le jeu.</summary>
        public bool Visible { get; private set; }

        /// <summary>Texte de l'écran.</summary>
        public static string Text(TextTable texts)
        {
            _ = texts ?? throw new ArgumentNullException(nameof(texts));
            return texts.Require(TextKey.TierDIntro);
        }

        /// <summary>Bouton « J'ai compris » ; sans effet si l'écran n'est pas affiché.</summary>
        public void Dismiss()
        {
            if (Visible)
            {
                Visible = false;
                Seen?.Invoke();
            }
        }
    }
}
