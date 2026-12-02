using Game.Core.Contracts;

namespace Game.AR.Tiers
{
    /// <summary>
    /// Suit le niveau d'appareil au fil des images, à partir des réponses de
    /// <see cref="DeviceTierRules"/>. Tant qu'aucune réponse n'est venue, le niveau est inconnu et
    /// le jeu attend (le monde n'est pas prêt) ; <see cref="Timeout"/> secondes après le démarrage
    /// de la session AR sans réponse, le niveau C, le plus prudent, est retenu pour ne pas bloquer
    /// le joueur. Une réponse ultérieure l'emporte : ARCore ne connaît la prise en charge de la
    /// profondeur qu'après le démarrage de la session et peut répondre C puis B. Mais tant que
    /// <see cref="Held"/> est vrai (partie en cours, hors scan), le niveau retenu ne change plus :
    /// la dernière réponse attend le relâchement, pour ne pas vider la grille en pleine partie.
    /// Sans Unity.
    /// </summary>
    public sealed class TierTracker
    {
        float? _start;
        bool _answered;
        DeviceTier _answer;

        /// <summary>Attente maximale d'une réponse, en secondes depuis le démarrage de la session
        /// AR, avant de retenir le niveau C. Valeur posée sans mesure, à confirmer sur appareil.</summary>
        public float Timeout { get; set; } = 5f;

        /// <summary>Vrai dès qu'une réponse est venue ou que l'attente a expiré.</summary>
        public bool IsKnown { get; private set; }

        /// <summary>Niveau retenu ; C tant qu'il n'est pas connu.</summary>
        public DeviceTier Tier { get; private set; } = DeviceTier.C;

        /// <summary>Vrai si le niveau C a été retenu faute de réponse.</summary>
        public bool TimedOut { get; private set; }

        /// <summary>La grille vient des plans détectés et non de la profondeur (niveau C connu).</summary>
        public bool UsesPlanes => IsKnown && Tier == DeviceTier.C;

        /// <summary>Niveau figé : un niveau déjà connu ne change plus jusqu'au relâchement, où la
        /// dernière réponse reçue entre-temps s'applique.</summary>
        public bool Held { get; set; }

        /// <summary>Une image.</summary>
        /// <param name="classified">Vrai si <see cref="DeviceTierRules.TryClassify"/> a répondu.</param>
        /// <param name="tier">Sa réponse.</param>
        /// <param name="time">Temps courant, en secondes, croissant.</param>
        /// <param name="sessionRunning">Vrai si la session AR a démarré : le délai part de la
        /// première image où il l'est.</param>
        /// <returns>Vrai si le niveau retenu ou son état connu a changé.</returns>
        public bool Update(bool classified, DeviceTier tier, float time, bool sessionRunning = true)
        {
            if (sessionRunning)
            {
                _start ??= time;
            }

            if (classified)
            {
                (_answered, _answer) = (true, tier);
            }

            (bool known, DeviceTier before) = (IsKnown, Tier);
            if (IsKnown && Held)
            {
                return false;
            }

            if (_answered)
            {
                (IsKnown, Tier, TimedOut) = (true, _answer, false);
            }
            else if (!IsKnown && _start.HasValue && time - _start.Value >= Timeout)
            {
                (IsKnown, Tier, TimedOut) = (true, DeviceTier.C, true);
            }

            return known != IsKnown || before != Tier;
        }
    }
}
