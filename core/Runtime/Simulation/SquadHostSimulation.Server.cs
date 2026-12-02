using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Core.Robots;

namespace Game.Core.Simulation
{
    /// <content>Ce qui vient du serveur : vie des robots et reprise après une migration d'hôte.</content>
    public sealed partial class SquadHostSimulation
    {
        /// <summary>Vie d'un robot d'après le serveur, appliquée au pas suivant.</summary>
        public void ApplyRobotDamaged(RobotDamagedMessage damaged)
        {
            _ = damaged ?? throw new ArgumentNullException(nameof(damaged));
            _health[damaged.RobotId] = Math.Max(0, damaged.Health);
            _damagedBy[damaged.RobotId] = UserOf(damaged.ByUserId, damaged.BySeat);
        }

        /// <summary>Robot détruit d'après le serveur, au pas suivant.</summary>
        public void ApplyKill(KillConfirmedMessage kill)
        {
            _ = kill ?? throw new ArgumentNullException(nameof(kill));
            _health[kill.RobotId] = 0;
            _damagedBy[kill.RobotId] = UserOf(kill.ByUserId, kill.BySeat);
        }

        /// <summary>
        /// Reprend les robots d'un instantané (<c>HostMigration.last_snapshot</c>) par
        /// <see cref="RobotSystem.Resume"/>, après <see cref="ApplyWave"/> et la vie connue. Un robot détruit,
        /// à vie nulle, absent du groupe ou déjà présent n'est pas repris ; un robot du groupe détruit dans
        /// l'instantané est tenu pour mort (vie nulle) et n'est jamais placé, même sans son <c>KillConfirmed</c>. La cible vient de
        /// <c>target_seat</c>, à défaut de <c>target_user_id</c> ; le lacet est en radians (ADR 0014).
        /// Le compteur de pas reprend à celui de l'instantané. Rend le nombre de robots repris.
        /// </summary>
        public int Resume(RobotSnapshotMessage snapshot, IReadOnlyList<SquadSeatState> seats)
        {
            _ = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            if (_wave == null)
            {
                return 0;
            }

            SetSeats(seats);
            Tick = Math.Max(Tick, snapshot.Tick);
            int resumed = 0;
            for (int n = 0; n < snapshot.Robots.Count; n++)
            {
                RobotPoseData pose = snapshot.Robots[n];
                if (pose.State == RobotState.Destroyed)
                {
                    if (Robots.Find(pose.RobotId) != null)
                    {
                        continue; // déjà simulé ici : l'état local prime, comme pour un robot vivant
                    }

                    // Détruit chez l'ancien hôte, même si son KillConfirmed n'est pas (encore) connu ici : tenu
                    // pour mort comme par ApplyKill, il n'est jamais replacé par Place.
                    _health[pose.RobotId] = 0;
                    continue;
                }

                int health = _health.TryGetValue(pose.RobotId, out int known) ? known : -1;
                if (health == 0 || !TypeOf(pose.RobotId, out RobotType type) || Robots.Find(pose.RobotId) != null)
                {
                    continue;
                }

                string target = pose.TargetSeat != 0 ? UserOfSeat(pose.TargetSeat) : pose.TargetUserId;
                health = health > 0 ? health : _config.Robots[type].Health;
                Robots.Resume(new RobotResume(pose.RobotId, type, pose.Position, pose.Yaw, pose.State, target, pose.AimProgress, health), ThreatLevel);
                _placed.Add(pose.RobotId);
                resumed++;
            }

            return resumed;
        }

        /// <summary>La vie des robots est celle du serveur (section 5) : l'hôte la recopie, ce qui
        /// déclenche aussi l'interruption de visée et la destruction.</summary>
        partial void SyncHealth()
        {
            for (int n = 0; n < Robots.Robots.Count; n++)
            {
                Robot robot = Robots.Robots[n];
                if (robot.State != RobotState.Destroyed && _health.TryGetValue(robot.Id, out int health) && health < robot.Health)
                {
                    Robots.ApplyDamage(robot.Id, robot.Health - health, _damagedBy[robot.Id]);
                }
            }
        }

        private bool TypeOf(uint robotId, out RobotType type)
        {
            IReadOnlyList<RobotSpawnData> spawns = _wave!.Spawns;
            for (int n = 0; n < spawns.Count; n++)
            {
                if (spawns[n].RobotId == robotId)
                {
                    type = spawns[n].Type;
                    return true;
                }
            }

            type = default;
            return false;
        }

        private string UserOfSeat(uint seat)
        {
            for (int n = 0; n < _seats.Count; n++)
            {
                if (_seats[n].Seat == seat)
                {
                    return _seats[n].UserId;
                }
            }

            return string.Empty;
        }

        private string UserOf(string userId, uint seat) => string.IsNullOrEmpty(userId) ? UserOfSeat(seat) : userId;
    }
}
