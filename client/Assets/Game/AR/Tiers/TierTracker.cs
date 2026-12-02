using Game.Core.Contracts;

namespace Game.AR.Tiers
{
    /// <summary>
    /// Suit le niveau d'appareil au fil des images, à partir des réponses de
    /// <see cref="DeviceTierRules"/>. Tant qu'aucune réponse n'est venue, le niveau est inconnu et
    /// le jeu attend (le monde n'est pas prêt) ; après <see cref="Timeout"/> secondes sans réponse,
    /// le niveau C, le plus prudent, est retenu pour ne pas bloquer le joueur. Une réponse ultérieure
    /// l'emporte toujours : ARCore ne connaît la prise en charge de la profondeur qu'après le
    /// démarrage de la session et peut répondre C puis B. Sans Unity.
    /// </summary>
    public sealed class TierTracker
    {
        float? _start;

        /// <summary>Attente maximale d'une réponse, en secondes, avant de retenir le niveau C.
        /// Valeur posée sans mesure, à confirmer sur appareil.</summary>
        public float Timeout { get; set; } = 5f;

        /// <summary>Vrai dès qu'une réponse est venue ou que l'attente a expiré.</summary>
        public bool IsKnown { get; private set; }

        /// <summary>Niveau retenu ; C tant qu'il n'est pas connu.</summary>
        public DeviceTier Tier { get; private set; } = DeviceTier.C;

        /// <summary>Vrai si le niveau C a été retenu faute de réponse.</summary>
        public bool TimedOut { get; private set; }

        /// <summary>La grille vient des plans détectés et non de la profondeur (niveau C connu).</summary>
        public bool UsesPlanes => IsKnown && Tier == DeviceTier.C;

        /// <summary>Une image.</summary>
        /// <param name="classified">Vrai si <see cref="DeviceTierRules.TryClassify"/> a répondu.</param>
        /// <param name="tier">Sa réponse.</param>
        /// <param name="time">Temps courant, en secondes, croissant.</param>
        /// <returns>Vrai si le niveau retenu ou son état connu a changé.</returns>
        public bool Update(bool classified, DeviceTier tier, float time)
        {
            _start ??= time;
            (bool known, DeviceTier before) = (IsKnown, Tier);
            if (classified)
            {
                (IsKnown, Tier, TimedOut) = (true, tier, false);
            }
            else if (!IsKnown && time - _start.Value >= Timeout)
            {
                (IsKnown, Tier, TimedOut) = (true, DeviceTier.C, true);
            }

            return known != IsKnown || before != Tier;
        }
    }
}
