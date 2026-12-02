using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <summary>État d'un robot. Seul <see cref="RobotSystem"/> le modifie.</summary>
    public sealed class Robot
    {
        internal readonly List<Vector3> Path;
        internal float TargetAge;
        internal float TargetEvalTimer;
        internal bool LineClear;
        internal float NoLineSeconds;
        internal float LineLostSeconds;
        internal bool WantsToken;
        internal float TokenWait;
        internal int AimDamage;
        internal float Stun;
        internal float Cooldown;
        internal int BurstShotsLeft;
        internal float BurstTimer;
        internal int ShotsAtPost;
        internal bool HasPost;
        internal Vector3 Post;
        internal int PathIndex;
        internal Vector3 PathGoal;
        internal bool HasPath;
        internal bool PathBlocked;
        internal float ReplanTimer;
        internal float DecisionTimer;
        internal bool NoCoverNearby;
        internal int CoverPhase;
        internal bool DestinationChosen;
        internal Vector3 Destination;
        internal float CruiseHeight;
        internal int OrbitSign;
        internal bool FlightBlocked;
        internal float PathRange;
        internal bool PathWithoutSight;
        internal float Backoff;
        internal int HeightTries;
        internal bool NeedsPost;
        internal int PostAttempt;
        internal bool Flanking;
        internal int FlankStage;
        internal float FlankLength = float.PositiveInfinity;

        /// <param name="id">Identifiant du robot.</param>
        /// <param name="config">Réglages de son type.</param>
        /// <param name="position">Position, au sens de <see cref="RobotBody"/>.</param>
        /// <param name="path">Liste de chemin à réutiliser (vidée ici), ou <c>null</c> pour une neuve.</param>
        internal Robot(uint id, RobotConfig config, Vector3 position, List<Vector3>? path = null)
        {
            Path = path ?? new List<Vector3>();
            Path.Clear();
            Id = id;
            Config = config;
            Position = position;
            Health = config.Health;
            CruiseHeight = position.Y;
            NeedsPost = config.PrefersFarthest;
        }

        public uint Id { get; }

        public RobotType Type => Config.Type;

        public RobotConfig Config { get; }

        /// <summary>Point du sol sous un robot au sol (y = 0) ; centre du corps d'un robot volant.
        /// Convention unique, écrite dans <see cref="RobotBody"/>.</summary>
        public Vector3 Position { get; internal set; }

        /// <summary>Rotation autour de Y, en radians, 0 vers +Z.</summary>
        public float Yaw { get; internal set; }

        public int Health { get; internal set; }

        public RobotState State { get; internal set; }

        /// <summary>Secondes passées dans <see cref="State"/>.</summary>
        public float StateSeconds { get; internal set; }

        public string? TargetPlayerId { get; internal set; }

        /// <summary>De 0 à 1 pendant la visée.</summary>
        public float AimProgress { get; internal set; }

        /// <summary>Vrai tant que le robot tient un jeton d'attaque.</summary>
        public bool HasAttackToken { get; internal set; }

        /// <summary>Position du canon : d'où part le tir. <c>muzzle_height_m</c> au-dessus de la base
        /// du corps, donc au centre de l'Éclaireur (<see cref="RobotBody.MuzzleOf"/>).</summary>
        public Vector3 Muzzle => RobotBody.MuzzleOf(Config, Position);
    }
}
