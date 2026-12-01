using System.Numerics;
using Game.Core.Balance;

namespace Game.Core.Combat
{
    /// <summary>
    /// Volume de touche d'un robot pour les tirs du joueur. Le corps est un cylindre vertical dont
    /// <see cref="Position"/> est le centre de la base : le point au sol d'un robot qui marche, le
    /// centre bas du corps d'un robot volant (le cylindre monte de <see cref="BodyHeightMeters"/>
    /// au-dessus). Le point faible est une sphère, en général à l'intérieur du corps.
    /// </summary>
    public readonly struct ShotTarget
    {
        public ShotTarget(
            uint robotId,
            Vector3 position,
            float bodyRadiusMeters,
            float bodyHeightMeters,
            Vector3 weakPointCenter,
            float weakPointRadiusMeters,
            bool targetable)
        {
            RobotId = robotId;
            Position = position;
            BodyRadiusMeters = bodyRadiusMeters;
            BodyHeightMeters = bodyHeightMeters;
            WeakPointCenter = weakPointCenter;
            WeakPointRadiusMeters = weakPointRadiusMeters;
            Targetable = targetable;
        }

        public uint RobotId { get; }

        /// <summary>Centre de la base du cylindre, dans le repère local.</summary>
        public Vector3 Position { get; }

        public float BodyRadiusMeters { get; }

        public float BodyHeightMeters { get; }

        public Vector3 WeakPointCenter { get; }

        public float WeakPointRadiusMeters { get; }

        /// <summary>Faux pour un robot détruit ou invulnérable : le tir le traverse.</summary>
        public bool Targetable { get; }

        /// <summary>
        /// Volume d'un robot d'après <c>robots.json</c> : le point faible est à
        /// <c>WeakPointHeightMeters</c> au-dessus de <paramref name="position"/>, sur l'axe du corps.
        /// </summary>
        public static ShotTarget FromRobot(uint robotId, Vector3 position, RobotConfig robot, bool targetable)
        {
            return new ShotTarget(
                robotId,
                position,
                robot.BodyRadiusMeters,
                robot.BodyHeightMeters,
                position + new Vector3(0f, robot.WeakPointHeightMeters, 0f),
                robot.WeakPointRadiusMeters,
                targetable);
        }
    }

    /// <summary>Ce qu'un tir a rencontré en premier.</summary>
    public enum ShotHitKind
    {
        None = 0,

        /// <summary>Géométrie réelle : mur, sol, meuble.</summary>
        World = 1,

        Robot = 2,
    }

    /// <summary>Résultat d'un tir du joueur.</summary>
    public readonly struct ShotResult
    {
        public ShotResult(ShotHitKind kind, Vector3 point, float distance, uint robotId, bool weakPoint, float damage)
        {
            Kind = kind;
            Point = point;
            Distance = distance;
            RobotId = robotId;
            WeakPoint = weakPoint;
            Damage = damage;
        }

        public ShotHitKind Kind { get; }

        /// <summary>Point d'impact ; sans objet si <see cref="Kind"/> vaut <see cref="ShotHitKind.None"/>.</summary>
        public Vector3 Point { get; }

        /// <summary>Distance de l'origine du tir à l'impact, en mètres.</summary>
        public float Distance { get; }

        /// <summary>Robot touché ; sans objet si <see cref="Kind"/> n'est pas <see cref="ShotHitKind.Robot"/>.</summary>
        public uint RobotId { get; }

        public bool WeakPoint { get; }

        /// <summary>Dégâts infligés au robot, non arrondis ; 0 hors robot.</summary>
        public float Damage { get; }
    }
}
