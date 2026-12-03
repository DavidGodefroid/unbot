using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Robots
{
    /// <content>Jetons d'attaque, Visée, Tir et interruption (annexes A et B).</content>
    public sealed partial class RobotSystem
    {
        private uint _nextShotSeq = 1;

        /// <summary>Attribue les jetons libres : par joueur visé, au robot qui attend depuis le
        /// plus longtemps, puis au plus petit identifiant.</summary>
        partial void GrantTokens(float dt)
        {
            int limit = TokenLimit(_threatLevel);
            while (true)
            {
                Robot? best = null;
                for (int n = 0; n < _robots.Count; n++)
                {
                    Robot robot = _robots[n];
                    if (robot.WantsToken && (best == null || robot.TokenWait > best.TokenWait) && TokensHeld(robot.TargetPlayerId) < limit)
                    {
                        best = robot;
                    }
                }

                if (best == null)
                {
                    break;
                }

                best.WantsToken = false;
                best.TokenWait = 0f;
                best.HasAttackToken = true;
                if (best.State == RobotState.InCover)
                {
                    StepOut(best);
                }
                else
                {
                    EnterAiming(best);
                }
            }

            for (int n = 0; n < _robots.Count; n++)
            {
                if (_robots[n].WantsToken)
                {
                    _robots[n].TokenWait += dt;
                }
            }
        }

        private int TokensHeld(string? playerId)
        {
            int held = 0;
            for (int n = 0; n < _robots.Count; n++)
            {
                if (_robots[n].HasAttackToken && string.Equals(_robots[n].TargetPlayerId, playerId, StringComparison.Ordinal))
                {
                    held++;
                }
            }

            return held;
        }

        /// <summary>Entre en Visée, d'où que vienne le robot, sauf si sa cible est au-delà de la
        /// distance d'engagement : il rend alors son jeton et repart en Avance.</summary>
        private void EnterAiming(Robot robot)
        {
            int index = IndexOfStanding(robot.TargetPlayerId);
            if (index < 0 || HorizontalDistance(robot.Position, _players[index].CameraPosition) > _config.MaxEngageDistanceMeters)
            {
                robot.HasAttackToken = false;
                Enter(robot, RobotState.Advancing);
                return;
            }

            Enter(robot, RobotState.Aiming);
            robot.AimDamage = 0;
            robot.LineLostSeconds = 0f;
            robot.HasPost = true;
            robot.Post = robot.Position;
            _events.Add(RobotEvent.AimStarted(robot.Id, robot.TargetPlayerId!));
        }

        /// <summary>Quitte Visée ou Tir sans tirer de nouveau : rend le jeton, puis Repositionnement
        /// (Avance pour un type qui ne se repositionne pas). Une rafale coupée compte sa pause pleine.</summary>
        partial void AbortAim(Robot robot, RobotAimInterruption reason)
        {
            if (robot.State == RobotState.Aiming)
            {
                _events.Add(RobotEvent.AimInterrupted(robot.Id, robot.TargetPlayerId ?? string.Empty, reason));
            }
            else if (robot.State == RobotState.Firing && robot.BurstShotsLeft > 0)
            {
                // Rafale coupée : le robot a tiré, sa pause commence (annexe B, état Tir ; le serveur la compte).
                robot.Cooldown = robot.Config.ShotCooldownSeconds;
            }

            robot.HasAttackToken = false;
            robot.BurstShotsLeft = 0;
            Enter(robot, robot.Config.Repositions ? RobotState.Repositioning : RobotState.Advancing);
        }

        partial void UpdateAiming(Robot robot, in RobotPlayerView target, float dt)
        {
            Face(robot, target.CameraPosition);
            if (HorizontalDistance(robot.Position, target.CameraPosition) > _config.MaxEngageDistanceMeters)
            {
                AbortAim(robot, RobotAimInterruption.OutOfRange);
                return;
            }

            robot.LineLostSeconds = robot.LineClear ? 0f : robot.LineLostSeconds + dt;
            if (robot.LineLostSeconds > _config.AimLineLostSeconds + TimeEpsilon)
            {
                AbortAim(robot, RobotAimInterruption.LineCut);
                return;
            }

            float aimTime = robot.Config.AimTimeSeconds;
            robot.AimProgress = MathF.Min(1f, robot.StateSeconds / aimTime);

            // La pause entre deux tirs est déjà écoulée pour toute visée commencée ici (jeton demandé à pause
            // nulle) ; elle ne retient que la visée d'un robot repris (Resume), qui compte une pause pleine.
            if (Elapsed(robot.StateSeconds, aimTime) && robot.Cooldown <= TimeEpsilon)
            {
                Enter(robot, RobotState.Firing);
                robot.BurstShotsLeft = robot.Config.ShotsPerBurst;
                robot.BurstTimer = 0f;
                FireShot(robot, target);
            }
        }

        partial void UpdateFiring(Robot robot, in RobotPlayerView target, float dt)
        {
            if (robot.BurstShotsLeft > 0)
            {
                robot.BurstTimer -= dt;
                if (HorizontalDistance(robot.Position, target.CameraPosition) > _config.MaxEngageDistanceMeters)
                {
                    // La cible est sortie de la distance d'engagement : la rafale s'arrête là.
                    EndBurst(robot);
                }
                else if (robot.BurstTimer <= TimeEpsilon)
                {
                    FireShot(robot, target);
                }
            }
            else if (robot.Config.Flies || robot.Cooldown <= TimeEpsilon)
            {
                // Un robot volant passe sa pause en Repositionnement, à tourner autour de sa cible.
                Enter(robot, robot.Config.Repositions ? RobotState.Repositioning : RobotState.Advancing);
            }
        }

        /// <summary>Émet l'intention de tir. Après la dernière balle, le robot rend son jeton
        /// et commence sa pause entre deux tirs.</summary>
        private void FireShot(Robot robot, in RobotPlayerView target)
        {
            RobotConfig config = robot.Config;
            Vector3 muzzle = robot.Muzzle;
            bool inRange = !(config.WeaponRangeMeters is float range) || Vector3.Distance(muzzle, target.CameraPosition) <= range;
            _events.Add(RobotEvent.Fired(
                robot.Id,
                target.PlayerId,
                muzzle,
                _geometry.IsLineClear(muzzle, target.CameraPosition),
                inRange,
                config.DamagePerShot,
                _nextShotSeq++));
            robot.BurstShotsLeft--;
            robot.BurstTimer += _config.BurstIntervalSeconds;
            if (robot.BurstShotsLeft == 0)
            {
                EndBurst(robot);
            }
        }

        private static void EndBurst(Robot robot)
        {
            robot.BurstShotsLeft = 0;
            robot.HasAttackToken = false;
            robot.Cooldown = robot.Config.ShotCooldownSeconds;
            robot.ShotsAtPost++;
        }

        /// <summary>Interruption : la part de vie maximale perdue pendant la visée atteint le seuil.</summary>
        partial void OnDamaged(Robot robot, int amount)
        {
            if (robot.State != RobotState.Aiming || !robot.Config.Interruptible)
            {
                return;
            }

            robot.AimDamage += amount;
            if (robot.AimDamage >= MathF.Ceiling((_config.InterruptHealthFraction * robot.Config.Health) - 1e-3f))
            {
                AbortAim(robot, RobotAimInterruption.Damage);
                robot.Stun = _config.InterruptDurationSeconds;
            }
        }

        partial void StepOut(Robot robot);
    }
}
