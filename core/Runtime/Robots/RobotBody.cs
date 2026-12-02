using System.Numerics;
using Game.Core.Balance;

namespace Game.Core.Robots
{
    /// <summary>
    /// Convention unique de position d'un robot, et les points de son corps qui en découlent.
    /// </summary>
    /// <remarks>
    /// <para><b>La position d'un robot au sol est le point du sol sous lui (y = 0) ; celle d'un robot
    /// volant est le centre de son corps.</b> C'est la valeur de <see cref="Robot.Position"/>, des
    /// positions d'apparition (<c>RobotPlacement.Position</c>) et de celles des messages de match
    /// (ADR 0001 : « cylindre vertical posé au sol, ou centré sur l'Éclaireur »). L'intervalle de vol
    /// (<c>flight_height_m</c>) borne donc la hauteur du centre.</para>
    /// <para>Les hauteurs de <c>robots.json</c> (<c>body.height_m</c>, <c>weak_point.height_m</c>,
    /// <c>muzzle_height_m</c>) se mesurent toutes depuis la base du corps : le sol pour un robot au
    /// sol, une demi-hauteur sous la position pour un robot volant. Tout ce qui a besoin d'un point
    /// du corps passe par ici : canon (<see cref="Robot.Muzzle"/>), volume de touche
    /// (<c>ShotTarget.FromRobot</c>), jugement « hors de vue » à l'apparition (<c>SpawnPlacer</c>),
    /// point visé par le joueur simulé.</para>
    /// </remarks>
    public static class RobotBody
    {
        /// <summary>Hauteur de la base du corps par rapport à la position : zéro au sol, moins une
        /// demi-hauteur de corps en vol.</summary>
        public static float BaseOffset(RobotConfig config)
        {
            return config.Flies ? -config.BodyHeightMeters / 2f : 0f;
        }

        /// <summary>Hauteur du canon par rapport à la position.</summary>
        public static float MuzzleOffset(RobotConfig config) => BaseOffset(config) + config.MuzzleHeightMeters;

        /// <summary>Centre de la base du cylindre du corps.</summary>
        public static Vector3 BaseOf(RobotConfig config, Vector3 position) => Raised(position, BaseOffset(config));

        /// <summary>Sommet du corps, sur son axe.</summary>
        public static Vector3 TopOf(RobotConfig config, Vector3 position) => Raised(position, BaseOffset(config) + config.BodyHeightMeters);

        /// <summary>Centre du corps.</summary>
        public static Vector3 CenterOf(RobotConfig config, Vector3 position)
        {
            return Raised(position, BaseOffset(config) + (config.BodyHeightMeters / 2f));
        }

        /// <summary>Canon : d'où part le tir du robot.</summary>
        public static Vector3 MuzzleOf(RobotConfig config, Vector3 position) => Raised(position, MuzzleOffset(config));

        /// <summary>Centre de la sphère du point faible.</summary>
        public static Vector3 WeakPointOf(RobotConfig config, Vector3 position)
        {
            return Raised(position, BaseOffset(config) + config.WeakPointHeightMeters);
        }

        private static Vector3 Raised(Vector3 position, float height) => new Vector3(position.X, position.Y + height, position.Z);
    }
}
