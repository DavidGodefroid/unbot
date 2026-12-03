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

namespace Game.Core.Tests.Squad
{
    /// <summary>Placement progressif de l'hôte d'escouade : règles du solo (annexe E), nouvel essai toutes les
    /// 2 s comme en solo, un rapport par lot, tout le groupe avant le retrait du serveur à 10 s (ADR 0008, point 4).</summary>
    public class SquadHostPlacementTests
    {
        // balance/spawn.json : spawn_point.min_distance_m, min_distance_if_visible_m ; GameSimulationOptions.SpawnRetrySeconds.
        private const float MinDistance = 3f;
        private const float MinDistanceIfVisible = 4f;
        private const float RetrySeconds = 2f;
        private const float ServerWithdrawSeconds = 10f;
        private const float StandingEye = 1.6f;
        private const float CrouchedEye = 0.9f;

        private static readonly RobotType[] Twelve =
        {
            RobotType.Scout, RobotType.Soldier, RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman,
            RobotType.Scout, RobotType.Soldier, RobotType.Scout, RobotType.Soldier, RobotType.Scout, RobotType.Soldier,
        };

        // Cour du banc d'escouade (tools/squad-sim) : 14 × 10 m, muret de 1,1 m ; deux joueurs accroupis derrière,
        // un à découvert devant, le quatrième accroupi à l'autre bout du muret.
        private static readonly Vector3[] Feet =
        {
            new Vector3(-0.5f, 0f, -3.2f), new Vector3(1.5f, 0f, -3.2f), new Vector3(0.5f, 0f, -1.3f), new Vector3(3.2f, 0f, -3.0f),
        };

        [Fact]
        public void Crouched_then_standing_players_get_all_twelve_robots_before_the_server_withdraws_them()
        {
            SquadHostWorld world = Yard(seed: 7);
            var reports = new List<(int Step, PlacementReportMessage Report, Vector3[] Cameras, (Vector3 Position, RobotType Type)[] Present)>();
            int stepCount = 0;
            (Vector3, RobotType)[] before = Array.Empty<(Vector3, RobotType)>();
            world.AfterStep = () =>
            {
                if (world.Sim.Placement != null)
                {
                    reports.Add((stepCount, world.Sim.Placement, world.Seats.Select(s => s.CameraPosition).ToArray(), before));
                }

                stepCount++;
            };

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 3, Twelve));
            for (int n = 0; n < SquadHostWorld.Steps(ServerWithdrawSeconds) - 1; n++)
            {
                SetEyes(world, crouched: n < SquadHostWorld.Steps(3f));
                before = world.Sim.Robots.Robots.Select(r => (r.Position, r.Type)).ToArray();
                world.Step();
            }

            uint[] reported = reports.SelectMany(r => r.Report.Robots).Select(r => r.RobotId).ToArray();
            Assert.Equal(Enumerable.Range(1, 12).Select(n => (uint)n), reported.OrderBy(id => id));
            // Depuis #23, la seconde liste du placeur est prise loin de toutes les caméras : le premier lot place tout
            // le groupe (avant, seulement une partie, et il fallait retenter debout). Les nouveaux essais restent
            // couverts par A_robot_without_a_valid_point_is_retried_every_two_seconds_with_the_current_cameras.
            Assert.Equal(12, Assert.Single(reports).Report.Robots.Count);
            Assert.Equal(12, world.Sim.Robots.Robots.Count);
            foreach (var (step, report, cameras, present) in reports)
            {
                Assert.Equal(0, step % SquadHostWorld.Steps(RetrySeconds));
                var placed = present.ToList();
                foreach (RobotPlacementData robot in report.Robots)
                {
                    RobotConfig config = SquadHostWorld.Config.Robots[world.Sim.Robots.Find(robot.RobotId)!.Type];
                    AssertSoloRules(world.Geometry, config, robot.Position, cameras, placed);
                    placed.Add((robot.Position, config.Type));
                }
            }
        }

        [Fact]
        public void A_robot_without_a_valid_point_is_retried_every_two_seconds_with_the_current_cameras()
        {
            SquadHostWorld world = Cornered();

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 3, RobotType.Soldier));
            world.Step();
            Assert.Empty(world.Sim.Robots.Robots);
            Assert.Empty(world.Placements);

            MoveAll(world, new Vector3(-3.5f, StandingEye, -3.5f));
            world.Step(SquadHostWorld.Steps(RetrySeconds) - 1);
            Assert.Empty(world.Sim.Robots.Robots);

            world.Step();
            Assert.Equal(1u, Assert.Single(Assert.Single(world.Placements).Robots).RobotId);

            world.Step(SquadHostWorld.Steps(RetrySeconds) * 2);
            Assert.Single(world.Placements);
        }

        [Fact]
        public void The_retry_delay_can_be_set_and_a_new_wave_tries_at_once()
        {
            SquadHostWorld world = Cornered();
            world.Sim.PlacementRetrySeconds = 0.5;

            world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 3, RobotType.Soldier));
            world.Step();
            MoveAll(world, new Vector3(-3.5f, StandingEye, -3.5f));
            world.Step(SquadHostWorld.Steps(0.5f) - 1);
            Assert.Empty(world.Placements);
            world.Step();
            Assert.Single(world.Placements);

            world.Sim.PlacementRetrySeconds = 60.0;
            Corner(world);
            world.Sim.ApplyWave(SquadHostWorld.Wave(2, MatchPhase.Encounter, 3, RobotType.Soldier));
            world.Step();
            MoveAll(world, new Vector3(-3.5f, StandingEye, -3.5f));
            world.Sim.ApplyWave(SquadHostWorld.Wave(3, MatchPhase.Encounter, 3, RobotType.Soldier));
            world.Step();
            Assert.Equal(2, world.Placements.Count);

            Assert.Throws<ArgumentOutOfRangeException>(() => world.Sim.PlacementRetrySeconds = 0.0);
            Assert.Throws<ArgumentOutOfRangeException>(() => world.Sim.PlacementRetrySeconds = double.PositiveInfinity);
            Assert.Throws<ArgumentOutOfRangeException>(() => world.Sim.PlacementRetrySeconds = double.NaN);
            Assert.Equal(60.0, world.Sim.PlacementRetrySeconds);
        }

        [Fact]
        public void Same_seed_and_inputs_give_the_same_batches()
        {
            string Run(ulong seed)
            {
                SquadHostWorld world = Yard(seed);
                world.Sim.ApplyWave(SquadHostWorld.Wave(1, MatchPhase.Encounter, 3, Twelve));
                for (int n = 0; n < SquadHostWorld.Steps(ServerWithdrawSeconds); n++)
                {
                    SetEyes(world, crouched: n < SquadHostWorld.Steps(3f));
                    world.Step();
                }

                return string.Join("|", world.Placements.Select(p => string.Join(";", p.Robots.Select(r => $"{r.RobotId}:{r.Position}")))) + "#" + world.Trace();
            }

            Assert.Equal(Run(7), Run(7));
        }

        private static SquadHostWorld Yard(ulong seed)
        {
            var yard = new FakeWorldGeometry(-7f, -4f, 7f, 6f);
            yard.AddWalls(2.5f);
            yard.AddBox(new Vector3(-6f, 0f, -2.2f), new Vector3(6f, 1.1f, -2.0f));
            var world = new SquadHostWorld(seed: seed, geometry: yard);
            SetEyes(world, crouched: true);
            return world;
        }

        /// <summary>Pièce de 8 × 8 m, un joueur près de chaque coin : tout point est à moins de 3 m de l'un d'eux.</summary>
        private static SquadHostWorld Cornered()
        {
            var world = new SquadHostWorld(geometry: new FakeWorldGeometry(-4f, -4f, 4f, 4f));
            Corner(world);
            return world;
        }

        private static void Corner(SquadHostWorld world)
        {
            for (int n = 0; n < 4; n++)
            {
                Vector3 at = new Vector3(n % 2 == 0 ? -2f : 2f, StandingEye, n < 2 ? -2f : 2f);
                world.Seats[n] = new SquadSeatState((uint)n + 1, world.Seats[n].UserId, true, PlayerStatus.Alive, at);
            }
        }

        private static void MoveAll(SquadHostWorld world, Vector3 camera)
        {
            for (int n = 0; n < 4; n++)
            {
                world.Seats[n] = new SquadSeatState((uint)n + 1, world.Seats[n].UserId, true, PlayerStatus.Alive, camera);
            }
        }

        /// <summary>Seat 3 reste à découvert et debout ; les autres sont accroupis derrière le muret ou debout.</summary>
        private static void SetEyes(SquadHostWorld world, bool crouched)
        {
            for (int n = 0; n < 4; n++)
            {
                float eye = crouched && n != 2 ? CrouchedEye : StandingEye;
                world.Seats[n] = new SquadSeatState((uint)n + 1, world.Seats[n].UserId, true, PlayerStatus.Alive, Feet[n] + new Vector3(0f, eye, 0f));
            }
        }

        private static void AssertSoloRules(
            FakeWorldGeometry geometry, RobotConfig robot, Vector3 position, Vector3[] cameras, List<(Vector3 Position, RobotType Type)> present)
        {
            Vector3 ground = new Vector3(position.X, 0f, position.Z);
            Assert.True(geometry.IsWalkable(ground), $"{position} : case non praticable");
            foreach (Vector3 camera in cameras)
            {
                float distance = Horizontal(position, camera);
                Assert.True(distance >= MinDistance, $"{position} à {distance} m de {camera}");
                bool seen = geometry.IsLineClear(RobotBody.MuzzleOf(robot, position), camera) || geometry.IsLineClear(RobotBody.TopOf(robot, position), camera);
                Assert.True(!seen || distance > MinDistanceIfVisible, $"{position} visible à {distance} m de {camera}");
            }

            foreach (var (other, type) in present)
            {
                float apart = robot.BodyRadiusMeters + SquadHostWorld.Config.Robots[type].BodyRadiusMeters;
                Assert.True(Horizontal(position, other) >= apart, $"{position} chevauche le robot en {other}");
            }
        }

        private static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();
    }
}
