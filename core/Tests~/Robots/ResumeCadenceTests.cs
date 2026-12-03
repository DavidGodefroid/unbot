using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>
    /// Décision de l'orchestrateur (#23) : après une migration, le premier tir d'un robot repris respecte la cadence
    /// que le serveur garde pour lui (<c>robotMayFire</c> de <c>server/internal/squad/plausible.go</c>, rejouée ici
    /// sans tolérance réseau). Parties tirées au hasard ; l'instantané a jusqu'à 0,4 s de retard, la reprise jusqu'à
    /// 1 s, et un robot qui a tiré depuis l'instantané est repris en Tir, comme le serveur l'écrit dans
    /// <c>HostMigration.last_snapshot</c>.
    /// </summary>
    public class ResumeCadenceTests
    {
        private const int Seeds = 60;

        private static readonly RobotType[] Types = { RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman };

        [Fact]
        public void The_first_shot_of_a_resumed_robot_never_breaks_the_server_cadence_rule()
        {
            var refused = new List<string>();
            int checkedShots = 0;
            for (ulong seed = 1; seed <= Seeds; seed++)
            {
                checkedShots += Play(seed, refused);
            }

            Assert.True(checkedShots > Seeds, $"{checkedShots} premiers tirs de robots repris vérifiés");
            Assert.True(refused.Count == 0, string.Join("\n", refused.Take(10).Prepend($"{refused.Count} tirs refusés")));
        }

        private static int Play(ulong seed, List<string> refused)
        {
            RobotsConfig config = RobotWorld.Config;
            var random = new SeededRandom(seed * 7919);
            var geometry = new FakeWorldGeometry(-20f, -20f, 20f, 20f);
            for (int b = 0; b < 4; b++)
            {
                float bx = (random.NextFloat() * 20f) - 10f;
                float bz = (random.NextFloat() * 20f) - 10f;
                geometry.AddBox(new Vector3(bx, 0f, bz), new Vector3(bx + 1.5f, 1.2f, bz + 0.3f));
            }

            var players = new List<RobotPlayerView>();
            int playerCount = 1 + ((int)(random.NextFloat() * 4f) % 4);
            for (int p = 0; p < playerCount; p++)
            {
                players.Add(new RobotPlayerView("p" + p, new Vector3((random.NextFloat() * 6f) - 3f, 1.6f, (random.NextFloat() * 6f) - 3f), true));
            }

            int threat = 1 + ((int)(random.NextFloat() * 5f) % 5);
            var events = new List<RobotEvent>();
            var system = new RobotSystem(config, events);
            var server = new Dictionary<uint, ServerRobot>();
            int robotCount = 3 + (int)(random.NextFloat() * 6f);
            for (uint id = 1; id <= robotCount; id++)
            {
                RobotType type = Types[(int)(random.NextFloat() * 4f) % 4];
                double angle = random.NextFloat() * Math.PI * 2;
                float radius = 5f + (random.NextFloat() * 6f);
                system.Spawn(id, type, new Vector3(radius * (float)Math.Cos(angle), type == RobotType.Scout ? 2f : 0f, radius * (float)Math.Sin(angle)));
                server[id] = new ServerRobot(config[type]);
            }

            int migrateAt = RobotWorld.Steps(8f + (random.NextFloat() * 20f));
            int snapshotAt = migrateAt - (int)(random.NextFloat() * 12f);
            int resumeAt = migrateAt + (int)(random.NextFloat() * 30f);
            var snapshot = new List<RobotResume>();
            var firedSinceSnapshot = new HashSet<uint>();
            var awaitingFirstShot = new HashSet<uint>();
            int seen = 0;
            int checkedShots = 0;
            for (int t = 0; t < resumeAt + RobotWorld.Steps(15f); t++)
            {
                if (random.NextFloat() < 0.02f)
                {
                    int p = (int)(random.NextFloat() * playerCount) % playerCount;
                    bool standing = random.NextFloat() > 0.25f;
                    players[p] = new RobotPlayerView(players[p].PlayerId, new Vector3((random.NextFloat() * 8f) - 4f, standing ? 1.6f : 0.4f, (random.NextFloat() * 8f) - 4f), standing);
                }

                if (t == snapshotAt)
                {
                    snapshot = system.Robots.Where(r => r.State != RobotState.Destroyed)
                        .Select(r => new RobotResume(r.Id, r.Type, r.Position, r.Yaw, r.State, r.TargetPlayerId, r.AimProgress, r.Health)).ToList();
                    firedSinceSnapshot.Clear();
                }

                if (t == migrateAt)
                {
                    // Ancien hôte perdu : plus rien ne tire jusqu'à la reprise par le nouvel hôte.
                    events = new List<RobotEvent>();
                    system = new RobotSystem(config, events);
                    seen = 0;
                }

                if (t >= migrateAt && t < resumeAt)
                {
                    continue;
                }

                if (t == resumeAt)
                {
                    foreach (RobotResume s in snapshot)
                    {
                        RobotResume resume = firedSinceSnapshot.Contains(s.Id)
                            ? new RobotResume(s.Id, s.Type, s.Position, s.Yaw, RobotState.Firing, s.TargetPlayerId, 0f, s.Health)
                            : s;
                        system.Resume(resume, threat);
                        awaitingFirstShot.Add(s.Id);
                    }
                }

                system.Tick(RobotWorld.Dt, geometry, players, threat, random);
                double now = (t + 1) * (double)RobotWorld.Dt;
                for (; seen < events.Count; seen++)
                {
                    RobotEvent e = events[seen];
                    if (e.Kind != RobotEventKind.Fired)
                    {
                        continue;
                    }

                    firedSinceSnapshot.Add(e.RobotId);
                    bool accepted = server[e.RobotId].MayFire(now, config.BurstIntervalSeconds);
                    if (awaitingFirstShot.Remove(e.RobotId))
                    {
                        checkedShots++;
                        if (!accepted)
                        {
                            refused.Add($"graine {seed} : robot {e.RobotId} ({server[e.RobotId].Type}) à {now:F2} s, repris à {resumeAt * RobotWorld.Dt:F2} s");
                        }
                    }
                }
            }

            return checkedShots;
        }

        /// <summary>État de cadence que le serveur garde par robot, et sa règle, sans tolérance réseau.</summary>
        private sealed class ServerRobot
        {
            private readonly RobotConfig _config;
            private double _lastShot = double.NaN;
            private double _burstStart;
            private int _burstShots;

            public ServerRobot(RobotConfig config)
            {
                _config = config;
            }

            public RobotType Type => _config.Type;

            public bool MayFire(double now, float burstInterval)
            {
                bool inBurst = _burstShots > 0 && _burstShots < _config.ShotsPerBurst
                    && now - _burstStart <= ((_config.ShotsPerBurst - 1) * burstInterval) + 1e-4;
                double ready = double.IsNaN(_lastShot) ? 0.0 : _lastShot + _config.ShotCooldownSeconds;
                if (inBurst)
                {
                    _burstShots++;
                }
                else if (now - ready >= _config.AimTimeSeconds - 1e-4)
                {
                    _burstStart = now;
                    _burstShots = 1;
                }
                else
                {
                    return false;
                }

                _lastShot = now;
                return true;
            }
        }
    }
}
