using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Navigation;

namespace Game.Core.Robots
{
    /// <content>
    /// Déplacement au sol sur le chemin de <see cref="GridPathfinder"/>. Cadence des A* : un
    /// robot calcule un chemin quand il prend une nouvelle destination, puis au plus une fois
    /// par <see cref="RobotSystemOptions.ReplanIntervalSeconds"/> si elle bouge de plus d'une
    /// case ou reste inaccessible ; le système en lance au plus
    /// <see cref="RobotSystemOptions.MaxPathSearchesPerTick"/> par pas, dans l'ordre des
    /// identifiants. Un robot qui attend son tour continue sur son ancien chemin.
    /// </content>
    public sealed partial class RobotSystem
    {
        private GridPathfinder _pathfinder = null!;
        private int _pathBudget;

        private static Vector3 Ground(Vector3 position)
        {
            return new Vector3(position.X, 0f, position.Z);
        }

        partial void OnCreated()
        {
            _pathfinder = new GridPathfinder(_options.PathMaxExploredNodes, _options.PathMaxRadiusMeters);
        }

        partial void BeginTick()
        {
            _pathBudget = _options.MaxPathSearchesPerTick;
        }

        /// <summary>Avance : le robot marche vers sa cible tant qu'il est au-delà de sa distance
        /// de combat, ou sans ligne dégagée et plus loin que sa distance minimale.</summary>
        partial void Approach(Robot robot, in RobotPlayerView target, float dt)
        {
            RobotConfig config = robot.Config;
            if (config.Flies)
            {
                FlyApproach(robot, target, dt);
                return;
            }

            float distance = HorizontalDistance(robot.Position, target.CameraPosition);
            bool tooFar = distance > MaxAimDistance(config);
            bool seeksLine = !robot.LineClear && distance > config.CombatDistanceMeters.Min;
            if (!HoldsPost(robot) && (tooFar || seeksLine))
            {
                MoveAlongPath(robot, Ground(target.CameraPosition), dt);
            }
        }

        /// <summary>Suit le chemin vers <paramref name="goal"/> (au sol) à la vitesse du type. Rend vrai
        /// une fois au bout. Sans chemin possible, <see cref="Robot.PathBlocked"/> est levé et
        /// le robot reste sur place.</summary>
        private bool MoveAlongPath(Robot robot, Vector3 goal, float dt)
        {
            bool stale = robot.HasPath && (robot.PathBlocked || HorizontalDistance(goal, robot.PathGoal) > _geometry.NavCellSize);
            if ((!robot.HasPath || (stale && robot.ReplanTimer <= 0f)) && _pathBudget > 0)
            {
                _pathBudget--;
                robot.ReplanTimer = _options.ReplanIntervalSeconds;
                robot.HasPath = true;
                robot.PathGoal = goal;
                robot.PathBlocked = !_pathfinder.FindPath(_geometry, robot.Position, goal, robot.Path);
                robot.PathIndex = 1;
            }

            if (!robot.HasPath || robot.PathBlocked)
            {
                return false;
            }

            float left = robot.Config.SpeedMetersPerSecond * dt;
            while (left > 0f && robot.PathIndex < robot.Path.Count)
            {
                Vector3 next = robot.Path[robot.PathIndex];
                if (!_geometry.IsWalkable(next))
                {
                    // Un obstacle est apparu sur le chemin : nouveau calcul au prochain pas.
                    robot.HasPath = false;
                    return false;
                }

                left = StepTowards(robot, next, left);
                if (left > 0f)
                {
                    robot.PathIndex++;
                }
            }

            // Le chemin s'arrête au centre de la dernière case : le dernier pas rejoint le point exact.
            return left > 0f && StepTowards(robot, robot.PathGoal, left) > 0f;
        }

        /// <summary>Avance en ligne droite d'au plus <paramref name="reach"/> mètres. Rend la
        /// distance qui reste à parcourir, positive si le point est atteint.</summary>
        private static float StepTowards(Robot robot, Vector3 point, float reach)
        {
            Vector3 delta = point - robot.Position;
            float length = delta.Length();
            Face(robot, point);
            if (length < reach)
            {
                robot.Position = point;
                return reach - length;
            }

            robot.Position += delta * (reach / length);
            return 0f;
        }

        partial void FlyApproach(Robot robot, in RobotPlayerView target, float dt);
    }
}
