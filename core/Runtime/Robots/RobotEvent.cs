using System.Numerics;

namespace Game.Core.Robots
{
    /// <summary>Un joueur vu par l'IA des robots : rien d'autre que ce qu'il faut pour le viser.</summary>
    public readonly struct RobotPlayerView
    {
        public RobotPlayerView(string playerId, Vector3 cameraPosition, bool standing)
        {
            PlayerId = playerId;
            CameraPosition = cameraPosition;
            Standing = standing;
        }

        public string PlayerId { get; }

        /// <summary>Position de la caméra, repère local de l'hôte.</summary>
        public Vector3 CameraPosition { get; }

        /// <summary>Faux pour un joueur à terre : il n'est jamais visé (annexe B).</summary>
        public bool Standing { get; }
    }

    /// <summary>Pourquoi une visée a été abandonnée.</summary>
    public enum RobotAimInterruption
    {
        None = 0,

        /// <summary>Ligne coupée plus longtemps que <c>aim_line_lost_s</c>.</summary>
        LineCut = 1,

        /// <summary>Trop de dégâts reçus pendant la visée.</summary>
        Damage = 2,

        /// <summary>Cible à terre ou partie.</summary>
        TargetLost = 3,

        /// <summary>Cible sortie de la distance d'engagement.</summary>
        OutOfRange = 4,
    }

    public enum RobotEventKind
    {
        /// <summary>L'effet de largage est terminé.</summary>
        Arrived = 0,

        /// <summary>Début de la visée : laser et signal sonore.</summary>
        AimStarted = 1,

        /// <summary>Visée abandonnée : ligne coupée, interruption ou cible perdue.</summary>
        AimInterrupted = 2,

        /// <summary>Intention de tir. Les dégâts sont appliqués ailleurs (section 5).</summary>
        Fired = 3,

        /// <summary>Entrée dans l'état Détruit : les points sont attribués ici, une seule fois.</summary>
        Destroyed = 4,
    }

    /// <summary>Événement émis par <see cref="RobotSystem"/>. Seuls les champs propres à
    /// <see cref="Kind"/> sont renseignés.</summary>
    public readonly struct RobotEvent
    {
        private RobotEvent(
            RobotEventKind kind, uint robotId, string? playerId, Vector3 muzzle, bool lineClear, bool inRange, int amount, uint shotSeq, RobotAimInterruption reason = RobotAimInterruption.None)
        {
            Reason = reason;
            Kind = kind;
            RobotId = robotId;
            PlayerId = playerId;
            Muzzle = muzzle;
            LineClear = lineClear;
            InRange = inRange;
            Amount = amount;
            ShotSeq = shotSeq;
        }

        public RobotEventKind Kind { get; }

        public uint RobotId { get; }

        /// <summary>Joueur visé, ou auteur de la destruction. <c>null</c> pour <see cref="RobotEventKind.Arrived"/>.</summary>
        public string? PlayerId { get; }

        /// <summary>Tir : position du canon.</summary>
        public Vector3 Muzzle { get; }

        /// <summary>Tir : <c>IsLineClear(canon, caméra)</c> à l'instant du tir, vu par la géométrie de la simulation.</summary>
        public bool LineClear { get; }

        /// <summary>Tir : la cible est à portée de l'arme (toujours vrai sans portée propre).</summary>
        public bool InRange { get; }

        /// <summary>Tir : dégâts du tir. Destruction : points du robot, avant multiplicateur de série.</summary>
        public int Amount { get; }

        /// <summary>Tir : numéro de séquence, croissant sur tout le système, à partir de 1.</summary>
        public uint ShotSeq { get; }

        /// <summary>Visée abandonnée : le motif.</summary>
        public RobotAimInterruption Reason { get; }

        /// <summary>Le tir touche (section 4, « Règle de couverture »).</summary>
        public bool Hits => Kind == RobotEventKind.Fired && LineClear && InRange;

        public static RobotEvent Arrived(uint robotId)
        {
            return new RobotEvent(RobotEventKind.Arrived, robotId, null, default, false, false, 0, 0);
        }

        public static RobotEvent AimStarted(uint robotId, string targetId)
        {
            return new RobotEvent(RobotEventKind.AimStarted, robotId, targetId, default, false, false, 0, 0);
        }

        public static RobotEvent AimInterrupted(uint robotId, string targetId, RobotAimInterruption reason)
        {
            return new RobotEvent(RobotEventKind.AimInterrupted, robotId, targetId, default, false, false, 0, 0, reason);
        }

        public static RobotEvent Fired(
            uint robotId, string targetId, Vector3 muzzle, bool lineClear, bool inRange, int damage, uint shotSeq)
        {
            return new RobotEvent(RobotEventKind.Fired, robotId, targetId, muzzle, lineClear, inRange, damage, shotSeq);
        }

        public static RobotEvent Destroyed(uint robotId, int points, string killedBy)
        {
            return new RobotEvent(RobotEventKind.Destroyed, robotId, killedBy, default, false, false, points, 0);
        }

        public override string ToString()
        {
            return $"{Kind} #{RobotId} {PlayerId} {Muzzle} {LineClear} {InRange} {Amount} {ShotSeq} {Reason}";
        }
    }
}
