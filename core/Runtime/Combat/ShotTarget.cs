using System.Numerics;
using Game.Core.Balance;
using Game.Core.Robots;

namespace Game.Core.Combat
{
    /// <summary>
    /// Volume de touche d'un robot pour les tirs du joueur. Le corps est un cylindre vertical dont
    /// <see cref="Position"/> est le centre de la base ; il monte de <see cref="BodyHeightMeters"/>
    /// au-dessus. Le point faible est une sphère, en général à l'intérieur du corps. Attention :
    /// la base du cylindre n'est PAS la position d'un robot volant, qui est le centre de son corps
    /// (<see cref="RobotBody"/>) ; <see cref="FromRobot(Robot, bool)"/> fait la conversion.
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

        /// <summary>Volume de touche d'un robot de la simulation, là où il est.</summary>
        /// <param name="robot">Le robot.</param>
        /// <param name="targetable">Faux s'il est détruit ou encore invulnérable.</param>
        public static ShotTarget FromRobot(Robot robot, bool targetable)
        {
            return FromRobot(robot.Id, robot.Position, robot.Config, targetable);
        }

        /// <summary>
        /// Volume d'un robot d'après <c>robots.json</c>. C'est la seule fabrique : tout le monde passe
        /// par elle, pour que la convention de position ne soit écrite qu'une fois.
        /// </summary>
        /// <param name="robotId">Identifiant du robot.</param>
        /// <param name="robotPosition">Position du robot au sens de <see cref="RobotBody"/> : point du
        /// sol pour un robot au sol, centre du corps pour un robot volant.</param>
        /// <param name="robot">Type du robot.</param>
        /// <param name="targetable">Faux s'il est détruit ou encore invulnérable.</param>
        public static ShotTarget FromRobot(uint robotId, Vector3 robotPosition, RobotConfig robot, bool targetable)
        {
            return new ShotTarget(
                robotId,
                RobotBody.BaseOf(robot, robotPosition),
                robot.BodyRadiusMeters,
                robot.BodyHeightMeters,
                RobotBody.WeakPointOf(robot, robotPosition),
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
