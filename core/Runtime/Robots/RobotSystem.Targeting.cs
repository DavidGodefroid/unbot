using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <content>Choix de cible (annexe B) : le joueur debout le plus proche avec une ligne
    /// dégagée depuis le canon, changement au plus toutes les <c>target_switch_min_s</c>,
    /// jamais un joueur à terre.</content>
    public sealed partial class RobotSystem
    {
        /// <summary>Rend l'indice de la cible dans <see cref="_players"/>, ou -1 sans personne à viser.
        /// Une cible à terre est quittée tout de suite ; sans ligne dégagée vers personne, le
        /// robot garde sa cible, ou prend le joueur debout le plus proche. À égale distance,
        /// le premier de la liste l'emporte. Un robot qui tient un jeton ne change pas de cible.</summary>
        private int SelectTarget(Robot robot, float dt)
        {
            robot.TargetAge += dt;
            robot.TargetEvalTimer -= dt;
            int current = IndexOfStanding(robot.TargetPlayerId);
            if (current < 0 && !robot.HasAttackToken)
            {
                robot.TargetPlayerId = null;
            }

            if (robot.HasAttackToken
                || (current >= 0 && (!Elapsed(robot.TargetAge, _config.TargetSwitchMinSeconds) || robot.TargetEvalTimer > 0f)))
            {
                return current;
            }

            robot.TargetEvalTimer = _options.DecisionIntervalSeconds;
            Vector3 muzzle = robot.Muzzle;
            int nearest = -1;
            int nearestInSight = -1;
            float nearestDistance = float.PositiveInfinity;
            float nearestInSightDistance = float.PositiveInfinity;
            for (int n = 0; n < _players.Count; n++)
            {
                RobotPlayerView player = _players[n];
                if (!player.Standing)
                {
                    continue;
                }

                float distance = Vector3.DistanceSquared(muzzle, player.CameraPosition);
                if (distance < nearestDistance)
                {
                    nearest = n;
                    nearestDistance = distance;
                }

                if (distance < nearestInSightDistance && _geometry.IsLineClear(muzzle, player.CameraPosition))
                {
                    nearestInSight = n;
                    nearestInSightDistance = distance;
                }
            }

            int chosen = nearestInSight >= 0 ? nearestInSight : (current >= 0 ? current : nearest);
            if (chosen != current)
            {
                robot.TargetPlayerId = chosen >= 0 ? _players[chosen].PlayerId : null;
                robot.TargetAge = 0f;
                if (robot.State == RobotState.InCover)
                {
                    // La couverture cachait de l'ancienne cible.
                    Enter(robot, RobotState.Advancing);
                }
            }

            return chosen;
        }

        private int IndexOfStanding(string? playerId)
        {
            for (int n = 0; playerId != null && n < _players.Count; n++)
            {
                if (_players[n].Standing && string.Equals(_players[n].PlayerId, playerId, System.StringComparison.Ordinal))
                {
                    return n;
                }
            }

            return -1;
        }
    }
}
