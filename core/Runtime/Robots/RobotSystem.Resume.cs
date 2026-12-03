using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <summary>Pose d'un robot à reprendre : ce que porte un instantané de match (<c>RobotPose</c>),
    /// plus son type et sa vie connus du serveur (ADR 0014, point 3).</summary>
    public readonly struct RobotResume
    {
        public RobotResume(uint id, RobotType type, Vector3 position, float yaw, RobotState state, string? targetPlayerId, float aimProgress, int health)
        {
            Id = id;
            Type = type;
            Position = position;
            Yaw = yaw;
            State = state;
            TargetPlayerId = targetPlayerId;
            AimProgress = aimProgress;
            Health = health;
        }

        public uint Id { get; }

        public RobotType Type { get; }

        /// <summary>Position, au sens de <see cref="RobotBody"/>.</summary>
        public Vector3 Position { get; }

        /// <summary>Rotation autour de Y, en radians.</summary>
        public float Yaw { get; }

        public RobotState State { get; }

        /// <summary>Joueur visé, <c>null</c> ou vide pour aucun.</summary>
        public string? TargetPlayerId { get; }

        /// <summary>De 0 à 1 pendant la visée.</summary>
        public float AimProgress { get; }

        /// <summary>Vie connue du serveur, plus de zéro ; plafonnée à la vie de son type.</summary>
        public int Health { get; }
    }

    /// <content>Reprise d'un robot depuis un instantané, après une migration d'hôte (ADR 0014, point 3).</content>
    public sealed partial class RobotSystem
    {
        /// <summary>
        /// Reprend un robot dans l'état de l'instantané, sans rejouer son Arrivée et sans événement.
        /// L'instantané ne porte ni le temps de recharge ni la rafale, que le serveur garde par robot : un
        /// robot repris se comporte comme s'il venait de tirer (décision de l'orchestrateur, #23). Sa pause
        /// entre deux tirs (<c>shot_cooldown_s</c>) commence pleine, quel que soit son état, et aucun tir ne
        /// part avant sa fin (le serveur refuserait par <c>FIRE_RATE</c>).
        /// <list type="bullet">
        /// <item>Arrivée : repris en Avance (l'effet de largage est déjà joué chez les autres).</item>
        /// <item>Avance, Mise à couvert, Repositionnement : il ne demande un jeton qu'après sa pause, puis
        /// vise un temps complet. Mise à couvert : il attend son jeton là où il est. Repositionnement : il
        /// choisit un nouveau poste.</item>
        /// <item>Visée : continue sa visée à la progression de l'instantané, jeton compris, s'il reste un
        /// jeton contre sa cible au niveau de menace donné, et ne tire qu'au bout de sa pause ; sinon, ou
        /// sans cible, repris en Avance.</item>
        /// <item>Tir : la rafale est finie et la pause entre deux tirs commence, pleine.</item>
        /// <item>Détruit : refusé.</item>
        /// </list>
        /// </summary>
        /// <param name="resume">Pose à reprendre.</param>
        /// <param name="threatLevel">Niveau de menace du groupe, de 1 à 5 (jetons d'attaque).</param>
        public Robot Resume(in RobotResume resume, int threatLevel)
        {
            if (resume.State == RobotState.Destroyed || resume.Health <= 0)
            {
                throw new ArgumentException("Un robot détruit ne se reprend pas.", nameof(resume));
            }

            Robot robot = Spawn(resume.Id, resume.Type, resume.Position);
            RobotConfig config = robot.Config;
            robot.Yaw = resume.Yaw;
            robot.Health = Math.Min(resume.Health, config.Health);
            robot.TargetPlayerId = string.IsNullOrEmpty(resume.TargetPlayerId) ? null : resume.TargetPlayerId;
            robot.NeedsPost = config.PrefersFarthest && resume.State == RobotState.Arriving;
            robot.Cooldown = config.ShotCooldownSeconds;
            switch (resume.State)
            {
                case RobotState.Aiming when robot.TargetPlayerId != null && TokensHeld(robot.TargetPlayerId) < TokenLimit(threatLevel):
                    Enter(robot, RobotState.Aiming);
                    robot.HasAttackToken = true;
                    robot.HasPost = true;
                    robot.Post = robot.Position;
                    robot.AimProgress = Math.Clamp(resume.AimProgress, 0f, 1f);
                    robot.StateSeconds = robot.AimProgress * config.AimTimeSeconds;
                    break;
                case RobotState.Firing:
                    Enter(robot, RobotState.Firing);
                    robot.HasPost = true;
                    robot.Post = robot.Position;
                    EndBurst(robot);
                    break;
                case RobotState.InCover:
                    Enter(robot, RobotState.InCover);
                    robot.Destination = robot.Position;
                    robot.CoverPhase = CoverWaiting;
                    break;
                case RobotState.Repositioning:
                    Enter(robot, RobotState.Repositioning);
                    break;
                default:
                    Enter(robot, RobotState.Advancing);
                    break;
            }

            return robot;
        }

        private int TokenLimit(int threatLevel)
        {
            return threatLevel >= _config.HighThreatMinLevel ? _config.AttackTokensHighThreat : _config.AttackTokensDefault;
        }
    }
}
