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
    /// ADR 0008, point 11 : le serveur applique aux tirs de l'hôte la cadence et le temps de visée de robots.json
    /// (<c>robotMayFire</c> de <c>server/internal/squad/plausible.go</c>). Ce banc rejoue cette règle, sans sa
    /// tolérance réseau, sur tous les tirs de robots d'une partie tirée au hasard (types, joueurs debout ou à terre,
    /// obstacles, dégâts) : aucun tir ne doit être de ceux que le serveur refuserait par <c>FIRE_RATE</c>.
    /// </summary>
    public class ServerCadenceTests
    {
        private const int Seeds = 40;
        private const float Seconds = 60f;

        private static readonly RobotType[] Types = { RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman };

        [Fact]
        public void No_robot_shot_breaks_the_server_cadence_rule()
        {
            var refused = new List<string>();
            for (ulong seed = 1; seed <= Seeds; seed++)
            {
                Play(seed, refused);
            }

            Assert.True(refused.Count == 0, string.Join("\n", refused.Take(10).Prepend($"{refused.Count} tirs refusés")));
        }

        private static void Play(ulong seed, List<string> refused)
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

            var events = new List<RobotEvent>();
            var system = new RobotSystem(config, events);
            var players = new List<RobotPlayerView>();
            int playerCount = 1 + ((int)(random.NextFloat() * 4f) % 4);
            for (int p = 0; p < playerCount; p++)
            {
                players.Add(new RobotPlayerView("p" + p, new Vector3((random.NextFloat() * 6f) - 3f, 1.6f, (random.NextFloat() * 6f) - 3f), true));
            }

            int threat = 1 + ((int)(random.NextFloat() * 5f) % 5);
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

            int seen = 0;
            for (int t = 0; t < RobotWorld.Steps(Seconds); t++)
            {
                if (random.NextFloat() < 0.02f)
                {
                    // Un joueur bouge, se couche ou tombe à terre, se relève : rafales coupées comprises.
                    int p = (int)(random.NextFloat() * playerCount) % playerCount;
                    bool standing = random.NextFloat() > 0.25f;
                    players[p] = new RobotPlayerView(players[p].PlayerId, new Vector3((random.NextFloat() * 8f) - 4f, standing ? 1.6f : 0.4f, (random.NextFloat() * 8f) - 4f), standing);
                }

                if (random.NextFloat() < 0.01f && system.Robots.Count > 0)
                {
                    Robot victim = system.Robots[(int)(random.NextFloat() * system.Robots.Count) % system.Robots.Count];
                    int amount = 10 + (int)(random.NextFloat() * 30f);
                    if (victim.State != RobotState.Destroyed && victim.State != RobotState.Arriving && victim.Health > amount + 5)
                    {
                        system.ApplyDamage(victim.Id, amount, "p0");
                    }
                }

                system.Tick(RobotWorld.Dt, geometry, players, threat, random);
                double now = (t + 1) * (double)RobotWorld.Dt;
                for (; seen < events.Count; seen++)
                {
                    RobotEvent e = events[seen];
                    if (e.Kind == RobotEventKind.Fired && !server[e.RobotId].MayFire(now, config.BurstIntervalSeconds))
                    {
                        refused.Add($"graine {seed} : robot {e.RobotId} ({server[e.RobotId].Type}) à {now:F2} s");
                    }
                }
            }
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
                    return false; // refusé : le serveur ne retient pas ce tir
                }

                _lastShot = now;
                return true;
            }
        }
    }
}
