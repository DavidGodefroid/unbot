using System;
using System.Numerics;
using Game.Core.Balance;

namespace Game.Core.Robots
{
    /// <content>
    /// Vol de l'Éclaireur (annexe B) : il ignore le sol, pas les obstacles. Il vole droit vers
    /// sa cible tant qu'il est trop loin, puis tourne autour d'elle à sa distance de combat,
    /// dans sa tranche de hauteur. Un pas qui finirait dans un obstacle est refusé et le sens
    /// de rotation s'inverse.
    /// </content>
    public sealed partial class RobotSystem
    {
        partial void FlyApproach(Robot robot, in RobotPlayerView target, float dt)
        {
            Vector3 above = new Vector3(target.CameraPosition.X, robot.CruiseHeight, target.CameraPosition.Z);
            if (HorizontalDistance(robot.Position, above) <= MaxAimDistance(robot.Config) || !FlyTowards(robot, above, dt))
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
            done = robot.Cooldown <= TimeEpsilon
                && (robot.FlightBlocked || HorizontalDistance(robot.Position, robot.Post) >= _config.RepositionMinDistanceMeters);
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
            float radius = Math.Clamp(distance, MathF.Max(config.CombatDistanceMeters.Min, _geometry.NavCellSize), MaxAimDistance(config));
            float angle = robot.OrbitSign * config.SpeedMetersPerSecond * dt / radius;
            Vector3 point = center + (RotateAroundY(direction, angle) * radius);
            point.Y = robot.CruiseHeight;
            if (!FlyTowards(robot, point, dt))
            {
                robot.OrbitSign = -robot.OrbitSign;
            }
        }

        private bool FlyTowards(Robot robot, Vector3 point, float dt)
        {
            Vector3 delta = point - robot.Position;
            float length = delta.Length();
            float reach = MathF.Min(length, robot.Config.SpeedMetersPerSecond * dt);
            Vector3 next = length > 1e-6f ? robot.Position + (delta * (reach / length)) : robot.Position;
            robot.FlightBlocked = _geometry.IsOccupied(next);
            if (robot.FlightBlocked)
            {
                return false;
            }

            Face(robot, point);
            robot.Position = next;
            return true;
        }
    }
}
