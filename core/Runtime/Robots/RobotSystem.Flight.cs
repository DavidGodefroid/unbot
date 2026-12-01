using System;
using System.Numerics;
using Game.Core.Balance;

namespace Game.Core.Robots
{
    /// <content>
    /// Vol de l'Éclaireur (annexe B) : il ignore le sol, pas les obstacles. Trop loin, il suit
    /// un chemin A* calculé dans sa tranche de vol, qui contourne les obstacles ; sans passage
    /// à sa hauteur, il en essaie une autre. À distance de combat, il tourne autour de sa
    /// cible ; devant un obstacle il change de hauteur si cela dégage le passage, sinon il
    /// inverse son sens. Sans ligne dégagée depuis <c>flank_after_s</c>, il contourne par le
    /// côté le plus court comme un robot au sol. Aucun pas ne finit dans un obstacle.
    /// </content>
    public sealed partial class RobotSystem
    {
        partial void FlyApproach(Robot robot, in RobotPlayerView target, float dt)
        {
            float range = MaxAimDistance(robot.Config);
            if (HorizontalDistance(robot.Position, target.CameraPosition) > range)
            {
                MoveAlongPath(robot, Ground(target.CameraPosition), range - (_geometry.NavCellSize * 0.5f), target.CameraPosition, dt);
            }
            else
            {
                Orbit(robot, target, dt);
            }
        }

        /// <summary>Repositionnement de l'Éclaireur : il tourne autour de sa cible, à une
        /// nouvelle hauteur de croisière, pendant sa pause entre deux tirs et jusqu'à être
        /// assez loin de son ancien poste (ou bloqué).</summary>
        partial void FlyReposition(Robot robot, in RobotPlayerView target, float dt, ref bool done)
        {
            if (!robot.DestinationChosen && robot.Config.FlightHeightMeters is FloatRange height)
            {
                robot.DestinationChosen = true;
                robot.CruiseHeight = height.Min + ((height.Max - height.Min) * _random.NextFloat());
            }

            Orbit(robot, target, dt);
            bool farEnough = !robot.HasPost
                || HorizontalDistance(robot.Position, robot.Post) >= _config.RepositionMinDistanceMeters;
            done = robot.Cooldown <= TimeEpsilon && (robot.FlightBlocked || farEnough);
        }

        private void Orbit(Robot robot, in RobotPlayerView target, float dt)
        {
            if (robot.OrbitSign == 0)
            {
                robot.OrbitSign = (_random.NextUInt() & 1u) == 0u ? 1 : -1;
            }

            Vector3 center = Ground(target.CameraPosition);
            Vector3 offset = Ground(robot.Position - center);
            float distance = offset.Length();
            Vector3 direction = distance > 1e-3f ? offset / distance : Vector3.UnitZ;
            RobotConfig config = robot.Config;
            float reach = config.SpeedMetersPerSecond * dt;
            float radius = Math.Clamp(distance, MathF.Max(config.CombatDistanceMeters.Min, _geometry.NavCellSize), MaxAimDistance(config));
            Vector3 point = center + (RotateAroundY(direction, robot.OrbitSign * reach / radius) * radius);
            robot.FlightBlocked = Step(robot, point, reach) < 0f;
            if (robot.FlightBlocked && !ChangeHeight(robot, point))
            {
                robot.OrbitSign = -robot.OrbitSign;
            }
        }

        /// <summary>Cherche dans la tranche de vol une hauteur (bas, haut, milieu) où le point
        /// visé et la verticale du robot sont libres, et en fait la hauteur de croisière.</summary>
        private bool ChangeHeight(Robot robot, Vector3 point)
        {
            if (!(robot.Config.FlightHeightMeters is FloatRange height))
            {
                return false;
            }

            Vector3 position = robot.Position;
            for (int n = 2; n >= 0; n--)
            {
                float candidate = height.Min + ((height.Max - height.Min) * 0.5f * ((n + 1) % 3));
                if (MathF.Abs(candidate - robot.CruiseHeight) > TimeEpsilon
                    && MathF.Abs(candidate - position.Y) > TimeEpsilon
                    && !_geometry.IsOccupied(new Vector3(point.X, candidate, point.Z))
                    && !_geometry.IsOccupied(new Vector3(position.X, candidate, position.Z)))
                {
                    robot.CruiseHeight = candidate;
                    robot.FlightBlocked = false;
                    return true;
                }
            }

            return false;
        }
    }
}
