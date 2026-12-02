using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <content>Mise à couvert (annexe B) : recherche d'un point, attente du jeton, sortie sur le côté.</content>
    public sealed partial class RobotSystem
    {
        private const int CoverGoing = 0;
        private const int CoverWaiting = 1;
        private const int CoverSteppingOut = 2;

        private readonly List<Vector3> _coverPoints = new List<Vector3>();

        /// <summary>
        /// En Avance, un type qui utilise les couvertures en cherche une dans le rayon de
        /// recherche, au plus une fois par <see cref="RobotSystemOptions.DecisionIntervalSeconds"/>,
        /// et ne demande pas de jeton tant qu'une recherche n'a rien donné. Le point retenu est
        /// le plus proche du robot parmi ceux d'où la cible est à distance de combat, qui sont
        /// assez loin du dernier poste de tir et d'où un pas de côté donne une ligne de tir
        /// (<see cref="CanFireFrom"/>). Le Tireur d'élite demande tous les points du rayon et
        /// prend le plus loin de sa cible.
        /// </summary>
        partial void SeekCover(Robot robot, in RobotPlayerView target, float dt, ref bool mayAim)
        {
            RobotConfig config = robot.Config;
            if (!config.UsesCover || HoldsPost(robot))
            {
                return;
            }

            robot.DecisionTimer -= dt;
            if (robot.DecisionTimer <= 0f)
            {
                robot.DecisionTimer = _options.DecisionIntervalSeconds;
                _coverPoints.Clear();
                var query = new CoverQuery(
                    robot.Position,
                    _config.CoverSearchRadiusMeters,
                    target.CameraPosition,
                    _config.CoverProbeHeightMeters,
                    config.PrefersFarthest ? int.MaxValue : _options.CoverCandidates);
                _geometry.FindCoverPoints(query, _coverPoints);

                // Le pas de côté éloigne un peu le robot : la couverture doit laisser la cible à portée après lui.
                float max = MaxAimDistance(config);
                float sidestep = MathF.Min(_config.CoverSidestepMeters, max);
                max = MathF.Sqrt((max * max) - (sidestep * sidestep));
                int chosen = -1;
                float chosenDistance = 0f;
                for (int n = 0; n < _coverPoints.Count && (chosen < 0 || config.PrefersFarthest); n++)
                {
                    Vector3 point = _coverPoints[n];
                    float distance = HorizontalDistance(point, target.CameraPosition);
                    bool usable = distance >= config.CombatDistanceMeters.Min && distance <= max
                        && !(robot.HasPost && HorizontalDistance(point, robot.Post) < _config.RepositionMinDistanceMeters);
                    if (usable && (chosen < 0 || distance > chosenDistance) && CanFireFrom(robot, point, target.CameraPosition))
                    {
                        chosen = n;
                        chosenDistance = distance;
                    }
                }

                if (chosen >= 0)
                {
                    Enter(robot, RobotState.InCover);
                    robot.Destination = _coverPoints[chosen];
                    return;
                }

                robot.NoCoverNearby = true;
            }

            mayAim = robot.NoCoverNearby;
        }

        /// <summary>Vrai si, de ce point de couverture, un pas de côté praticable donne une ligne
        /// dégagée vers la cible. Sans cela le robot sortirait viser un mur, perdrait sa visée et
        /// repartirait vers une autre couverture, indéfiniment et sans jamais tirer.</summary>
        private bool CanFireFrom(Robot robot, Vector3 cover, Vector3 camera)
        {
            Vector3 forward = Ground(camera - cover);
            if (forward.LengthSquared() < 1e-8f)
            {
                return false;
            }

            forward = Vector3.Normalize(forward);
            Vector3 side = new Vector3(-forward.Z, 0f, forward.X) * _config.CoverSidestepMeters;
            Vector3 muzzle = robot.Muzzle - robot.Position;
            cover.Y = 0f;
            return (IsSegmentWalkable(cover, cover + side) && _geometry.IsLineClear(cover + side + muzzle, camera))
                || (IsSegmentWalkable(cover, cover - side) && _geometry.IsLineClear(cover - side + muzzle, camera));
        }

        partial void UpdateInCover(Robot robot, in RobotPlayerView target, float dt)
        {
            if (robot.CoverPhase == CoverSteppingOut)
            {
                // Arrivé, ou arrêté par un obstacle apparu entre-temps : il vise de là où il est.
                if (Step(robot, robot.Destination, robot.Config.SpeedMetersPerSecond * dt) != 0f)
                {
                    EnterAiming(robot);
                }

                return;
            }

            if (robot.CoverPhase == CoverGoing)
            {
                // Sans chemin possible, le robot attend son jeton là où il est.
                if (!MoveAlongPath(robot, robot.Destination, 0f, default, dt) && !robot.PathBlocked)
                {
                    return;
                }

                robot.CoverPhase = CoverWaiting;
            }

            if (HorizontalDistance(robot.Position, target.CameraPosition) > _config.MaxEngageDistanceMeters)
            {
                // La cible est partie hors d'engagement : la couverture ne sert plus.
                Enter(robot, RobotState.Advancing);
                return;
            }

            robot.WantsToken = robot.Cooldown <= TimeEpsilon;
        }

        /// <summary>Jeton obtenu à couvert : le robot sort de <c>sidestep_m</c> sur le côté,
        /// perpendiculairement à la direction de sa cible. Un côté est praticable si toutes les
        /// cases traversées sont marchables. Il préfère le côté d'où la ligne est dégagée, le
        /// gauche d'abord ; sans côté praticable, il vise de là où il est.</summary>
        partial void StepOut(Robot robot)
        {
            Vector3 camera = _players[IndexOfStanding(robot.TargetPlayerId)].CameraPosition;
            Vector3 forward = Ground(camera - robot.Position);
            if (forward.LengthSquared() < 1e-8f)
            {
                EnterAiming(robot);
                return;
            }

            forward = Vector3.Normalize(forward);
            Vector3 side = new Vector3(-forward.Z, 0f, forward.X) * _config.CoverSidestepMeters;
            Vector3 muzzle = robot.Muzzle - robot.Position;
            Vector3 left = robot.Position + side;
            Vector3 right = robot.Position - side;
            bool leftWalkable = IsSegmentWalkable(robot.Position, left);
            bool rightWalkable = IsSegmentWalkable(robot.Position, right);
            if (leftWalkable && _geometry.IsLineClear(left + muzzle, camera))
            {
                robot.Destination = left;
            }
            else if (rightWalkable && _geometry.IsLineClear(right + muzzle, camera))
            {
                robot.Destination = right;
            }
            else if (leftWalkable || rightWalkable)
            {
                robot.Destination = leftWalkable ? left : right;
            }
            else
            {
                EnterAiming(robot);
                return;
            }

            robot.CoverPhase = CoverSteppingOut;
        }

        /// <summary>Vrai si le segment ne quitte pas les cases marchables (sondé tous les quarts de case).</summary>
        private bool IsSegmentWalkable(Vector3 from, Vector3 to)
        {
            int steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(from, to) / (_geometry.NavCellSize * 0.25f)));
            for (int n = 1; n <= steps; n++)
            {
                if (!_geometry.IsWalkable(Vector3.Lerp(from, to, (float)n / steps)))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
