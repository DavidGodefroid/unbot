using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <content>Un pas d'un robot arrivé et vivant : cible, ligne de tir, puis décision selon l'état (annexe B).</content>
    public sealed partial class RobotSystem
    {
        /// <summary>Distance horizontale au-delà de laquelle le robot n'entre pas en Visée : sa
        /// distance de combat, bornée par l'engagement maximal et la portée de son arme.</summary>
        private float MaxAimDistance(RobotConfig config)
        {
            float max = MathF.Min(config.CombatDistanceMeters.Max, _config.MaxEngageDistanceMeters);
            return config.WeaponRangeMeters is float range ? MathF.Min(max, range) : max;
        }

        /// <summary>Le Tireur d'élite garde son poste tant qu'il n'y a pas tiré assez de fois.</summary>
        private static bool HoldsPost(Robot robot)
        {
            return robot.Config.RelocateAfterShots is int shots && robot.ShotsAtPost > 0 && robot.ShotsAtPost < shots;
        }

        partial void UpdateActive(Robot robot, float dt)
        {
            robot.Cooldown = MathF.Max(0f, robot.Cooldown - dt);
            robot.ReplanTimer = MathF.Max(0f, robot.ReplanTimer - dt);
            robot.WantsToken = false;
            bool stunned = robot.Stun > 0f;
            robot.Stun = MathF.Max(0f, robot.Stun - dt);
            int index = SelectTarget(robot, dt);
            if (index < 0)
            {
                // Personne à viser : le robot attend sur place et rend son jeton.
                if (robot.HasAttackToken)
                {
                    AbortAim(robot, RobotAimInterruption.TargetLost);
                }

                return;
            }

            RobotPlayerView target = _players[index];
            robot.LineClear = _geometry.IsLineClear(robot.Muzzle, target.CameraPosition);
            robot.NoLineSeconds = robot.LineClear || robot.State == RobotState.InCover ? 0f : robot.NoLineSeconds + dt;
            if (stunned)
            {
                return;
            }

            switch (robot.State)
            {
                case RobotState.Advancing:
                    UpdateAdvancing(robot, target, dt);
                    break;
                case RobotState.InCover:
                    UpdateInCover(robot, target, dt);
                    break;
                case RobotState.Aiming:
                    UpdateAiming(robot, target, dt);
                    break;
                case RobotState.Firing:
                    UpdateFiring(robot, target, dt);
                    break;
                default:
                    bool done = true;
                    RepositionStep(robot, target, dt, ref done);
                    if (done)
                    {
                        Enter(robot, RobotState.Advancing);
                    }

                    break;
            }
        }

        private void UpdateAdvancing(Robot robot, in RobotPlayerView target, float dt)
        {
            RobotConfig config = robot.Config;
            bool busy = false;
            SeekFarPost(robot, target, dt, ref busy);
            if (busy)
            {
                return;
            }

            if (config.Repositions && Elapsed(robot.NoLineSeconds, _config.FlankAfterSeconds))
            {
                // Sans ligne dégagée depuis trop longtemps : contournement.
                Enter(robot, RobotState.Repositioning);
                return;
            }

            bool mayAim = true;
            SeekCover(robot, target, dt, ref mayAim);
            if (robot.State != RobotState.Advancing)
            {
                return;
            }

            // La ligne qui sert à demander le jeton est celle d'après le déplacement de ce pas.
            Vector3 before = robot.Position;
            Approach(robot, target, dt);
            if (robot.Position != before)
            {
                robot.LineClear = _geometry.IsLineClear(robot.Muzzle, target.CameraPosition);
            }

            // Sans chemin possible, le robot tire de là où il est, dans la limite d'engagement.
            float distance = HorizontalDistance(robot.Position, target.CameraPosition);
            bool inReach = distance <= MaxAimDistance(config)
                || (robot.PathBlocked && distance <= _config.MaxEngageDistanceMeters);
            robot.WantsToken = mayAim && robot.LineClear && inReach && robot.Cooldown <= TimeEpsilon;
        }

        private static void Face(Robot robot, Vector3 point)
        {
            Vector3 delta = point - robot.Position;
            if ((delta.X * delta.X) + (delta.Z * delta.Z) > 1e-8f)
            {
                robot.Yaw = MathF.Atan2(delta.X, delta.Z);
            }
        }

        partial void AbortAim(Robot robot, RobotAimInterruption reason);

        partial void SeekFarPost(Robot robot, in RobotPlayerView target, float dt, ref bool busy);

        partial void UpdateAiming(Robot robot, in RobotPlayerView target, float dt);

        partial void UpdateFiring(Robot robot, in RobotPlayerView target, float dt);

        partial void Approach(Robot robot, in RobotPlayerView target, float dt);

        partial void SeekCover(Robot robot, in RobotPlayerView target, float dt, ref bool mayAim);

        partial void UpdateInCover(Robot robot, in RobotPlayerView target, float dt);

        partial void RepositionStep(Robot robot, in RobotPlayerView target, float dt, ref bool done);
    }
}
