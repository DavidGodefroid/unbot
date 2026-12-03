using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>
    /// Niveau d'appareil de la session, seule source de vérité de la présentation : l'appli crée une
    /// instance, la donne au HUD (<see cref="HudModel.TierState"/>) et aux écrans de menu, et pose le
    /// niveau une fois connu (<see cref="SetTier"/>). Avant, il vaut <see cref="DeviceTier.A"/> :
    /// comportement des niveaux A, B, C.
    /// </summary>
    public sealed class TierState
    {
        public DeviceTier Tier { get; private set; }

        public void SetTier(DeviceTier tier)
        {
            Tier = tier;
        }

        /// <summary>
        /// Écran Escouade : clé de l'explication qu'il affiche seule, sans action, ou <c>null</c>
        /// quand il montre ses actions. Au niveau D (ADR 0016, point 9), l'escouade n'est pas
        /// disponible sur ce téléphone, que le lien vienne du bouton de la pause ou d'un lien ouvert ;
        /// sinon, sans écran d'escouade possible (hors connexion, mode test), le message hors connexion.
        /// </summary>
        /// <param name="squadPossible">Un écran d'escouade existe pour cette session.</param>
        public string SquadExplanationKey(bool squadPossible)
        {
            return Tier == DeviceTier.D ? TextKey.SquadUnavailableTierD
                : squadPossible ? null
                : TextKey.SquadOffline;
        }
    }
}
