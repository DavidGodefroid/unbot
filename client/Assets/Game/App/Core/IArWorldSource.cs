using System.Numerics;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// Ce que la session de jeu lit du monde AR. <c>Game.AR.ArWorld</c> (pile #11, pas encore
    /// fusionnée) la satisfera par un adaptateur d'une ligne par membre : <c>Geometry</c>,
    /// <c>PlayerPose</c>, <c>TryGetDeviceTier</c>, <c>Frame.ToSession</c>.
    /// </summary>
    public interface IArWorldSource
    {
        /// <summary>Vrai quand la géométrie et la pose existent (session AR démarrée).</summary>
        bool IsReady { get; }

        IWorldGeometry Geometry { get; }

        IPlayerPose Pose { get; }

        DeviceTier Tier { get; }

        /// <summary>Vrai pendant une partie hors scan : le niveau d'appareil, donc la source de la
        /// grille d'occupation, ne change plus ; une bascule (C puis B sur ARCore) attend le scan.</summary>
        void HoldTier(bool hold);

        /// <summary>Repère du jeu (sol à y = 0) vers celui de la scène Unity (session AR).</summary>
        Vector3 ToScene(Vector3 game);
    }
}
