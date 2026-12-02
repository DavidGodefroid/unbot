using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Game.Core.Tests.Robots
{
    /// <summary>
    /// Invariants tenus à chaque pas, 120 s durant, dans les trois pièces de la spec, pour 1, 4
    /// et 12 robots de chaque type, deux graines, joueur immobile puis mobile
    /// (x = a·sin 0,2t ; z = b·sin 0,1t, avec a = 1,5 m et b = 6 m dans la rue, ramenés aux
    /// dimensions du salon et du couloir) :
    /// aucun robot au sol hors d'une case marchable ni dans un obstacle, aucun Éclaireur dans un
    /// obstacle ni hors de sa tranche de vol, aucune Visée ni aucun tir au-delà de 12 m, jamais
    /// plus de jetons que la limite, jamais plus de A* par pas que le budget, et aucun robot
    /// immobile et sans ligne dégagée plus de 12 s tant que le joueur est atteignable
    /// (<see cref="LivenessMonitor"/> ; le joueur mobile traverse les murs du salon et du couloir,
    /// d'où il n'est visible de nulle part).
    /// </summary>
    public class RobotInvariantTests
    {
        private const float Seconds = 120f;

        private static readonly RobotType[] Types = { RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman };
        private static readonly int[] Counts = { 1, 4, 12 };
        private static readonly ulong[] Seeds = { 11, 23 };

        private readonly ITestOutputHelper _output;

        public RobotInvariantTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Street", false)]
        [InlineData("Street", true)]
        [InlineData("LivingRoom", false)]
        [InlineData("LivingRoom", true)]
        [InlineData("Corridor", false)]
        [InlineData("Corridor", true)]
        public void Invariants_hold_at_every_step(string room, bool mobile)
        {
            int runs = 0;
            int shots = 0;
            int hits = 0;
            int aims = 0;
            float farthestAim = 0f;
            float worstIdle = 0f;
            foreach (RobotType type in Types)
            {
                foreach (int count in Counts)
                {
                    foreach (ulong seed in Seeds)
                    {
                        Run(room, mobile, type, count, seed, ref shots, ref hits, ref aims, ref farthestAim, ref worstIdle);
                        runs++;
                    }
                }
            }

            _output.WriteLine(
                $"{room}, joueur {(mobile ? "mobile" : "immobile")} : {runs} exécutions de {Seconds} s, {aims} visées "
                + $"(la plus lointaine à {farthestAim:F2} m), {shots} tirs dont {hits} touchent, "
                + $"au plus {worstIdle:F1} s sans ligne ni déplacement, aucune violation.");
            Assert.True(farthestAim <= 12f);
        }

        private static FakeWorldGeometry Build(string room, out float amplitudeX, out float amplitudeZ)
        {
            switch (room)
            {
                case "Street":
                    amplitudeX = 1.5f;
                    amplitudeZ = 6f;
                    return FakeWorldGeometry.Street();
                case "LivingRoom":
                    amplitudeX = 1.5f;
                    amplitudeZ = 2f;
                    return FakeWorldGeometry.LivingRoom();
                default:
                    amplitudeX = 0.3f;
                    amplitudeZ = 3.5f;
                    return FakeWorldGeometry.Corridor();
            }
        }

        private static void Run(
            string room, bool mobile, RobotType type, int count, ulong seed, ref int shots, ref int hits, ref int aims, ref float farthestAim, ref float worstIdle)
        {
            FakeWorldGeometry geometry = Build(room, out float amplitudeX, out float amplitudeZ);
            Vector3 start = geometry.PlayerPosition;
            var world = new RobotWorld(geometry, seed);
            world.Player("p1", start.X, start.Z);
            var spawns = new List<Vector3>();
            geometry.FindSpawnPoints(new SpawnQuery(start, 2f, 30f, 0.3f, true, 64), spawns);
            Assert.NotEmpty(spawns);
            for (int n = 0; n < count; n++)
            {
                Vector3 spawn = spawns[(int)((seed + (ulong)(n * 7)) % (ulong)spawns.Count)];
                world.Spawn(type, spawn.X, spawn.Z);
            }

            string context = $"{room} mobile={mobile} {type}×{count} graine {seed}";
            int limit = RobotWorld.Config.AttackTokensDefault;
            int seen = 0;
            int runShots = 0;
            int runHits = 0;
            int runAims = 0;
            float runFarthest = 0f;
            var liveness = new LivenessMonitor(geometry, RobotWorld.Config, RobotWorld.Dt);
            world.AfterTick = () =>
            {
                Vector3 camera = world.Players[0].CameraPosition;
                string? frozen = liveness.Observe(world.System.Robots, camera, playerStanding: true);
                Assert.True(frozen == null, $"{context} pas {world.Ticks} : {frozen}");
                int tokens = 0;
                IReadOnlyList<Robot> robots = world.System.Robots;
                for (int n = 0; n < robots.Count; n++)
                {
                    Robot robot = robots[n];
                    Vector3 p = robot.Position;
                    tokens += robot.HasAttackToken ? 1 : 0;
                    if (type == RobotType.Scout)
                    {
                        Assert.True(!geometry.IsOccupied(p) && p.Y >= 1.5f && p.Y <= 2.5f, $"{context} pas {world.Ticks} : Éclaireur en {p}");
                    }
                    else
                    {
                        Assert.True(
                            geometry.IsWalkable(p) && !geometry.IsOccupied(p) && !geometry.IsOccupied(p + new Vector3(0f, 1f, 0f)),
                            $"{context} pas {world.Ticks} : robot {robot.Id} en {p}, état {robot.State}");
                    }

                    if (robot.State == RobotState.Aiming)
                    {
                        float distance = new Vector2(p.X - camera.X, p.Z - camera.Z).Length();
                        Assert.True(distance <= 12f, $"{context} pas {world.Ticks} : Visée à {distance} m");
                    }
                }

                Assert.True(tokens <= limit, $"{context} pas {world.Ticks} : {tokens} jetons");
                Assert.True(world.System.PathSearchesLastTick <= 2, $"{context} pas {world.Ticks} : {world.System.PathSearchesLastTick} A*");
                for (; seen < world.Events.Count; seen++)
                {
                    RobotEvent e = world.Events[seen];
                    if (e.Kind == RobotEventKind.Fired)
                    {
                        float distance = new Vector2(e.Muzzle.X - camera.X, e.Muzzle.Z - camera.Z).Length();
                        Assert.True(distance <= 12f, $"{context} pas {world.Ticks} : tir à {distance} m");
                        runShots++;
                        runHits += e.Hits ? 1 : 0;
                    }
                    else if (e.Kind == RobotEventKind.AimStarted)
                    {
                        Vector3 p = world.System.Find(e.RobotId)!.Position;
                        runFarthest = MathF.Max(runFarthest, new Vector2(p.X - camera.X, p.Z - camera.Z).Length());
                        runAims++;
                    }
                }

                if (mobile)
                {
                    float t = world.Ticks * RobotWorld.Dt;
                    world.Player("p1", start.X + (amplitudeX * MathF.Sin(0.2f * t)), start.Z + (amplitudeZ * MathF.Sin(0.1f * t)));
                }
            };

            world.Tick(RobotWorld.Steps(Seconds));

            Assert.True(runShots > 0, $"{context} : aucun tir en {Seconds} s");
            shots += runShots;
            hits += runHits;
            aims += runAims;
            farthestAim = MathF.Max(farthestAim, runFarthest);
            worstIdle = MathF.Max(worstIdle, liveness.WorstSeconds);
        }
    }
}
