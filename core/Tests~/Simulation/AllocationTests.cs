using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Navigation;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Spawning;
using Game.Core.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Pas d'allocation évitable dans ce qui tourne à 30 Hz. Avant correction, un pas en plein combat
    /// allouait 1,8 Mo (tampons d'un A* créés à la première recherche, puis recréés après chaque mort
    /// du joueur) et chaque arrivée de groupe 0,2 à 0,6 Mo (un énumérateur par lecture de
    /// <c>RobotsConfig[type]</c>, lu des milliers de fois par placement).
    /// </summary>
    public class AllocationTests
    {
        /// <summary>« Quelques ko » : plafond par pas en régime établi. Le pire mesuré est de 3,9 ko, à
        /// l'arrivée d'un groupe (les robots eux-mêmes, la liste des kills, le résumé).</summary>
        private const long MaxBytesPerStep = 8 * 1024;

        private readonly ITestOutputHelper _output;

        public AllocationTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static long Allocated(Action action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        [Theory]
        [InlineData(FakeBackendMode.Online)]
        [InlineData(FakeBackendMode.Offline)]
        public void Five_minutes_in_the_street_after_the_first_group_never_allocate_more_than_a_few_kilobytes_in_a_step(FakeBackendMode mode)
        {
            // Rue en ligne, graine 163 : la partie où la relecture a mesuré 1,8 Mo aux pas 137, 1965 et 5571.
            var world = new SimWorld(FakeWorldGeometry.Street(), 163, mode, start: new Vector3(0.1f, 1.6f, -8.1f));
            GameSimulation sim = world.Sim;
            int groups = 0;
            int measured = 0;
            int deaths = 0;
            long worst = 0;
            long total = 0;
            uint worstStep = 0;
            while (measured < SimWorld.Steps(300))
            {
                PlayerInput input = world.Player.Next();
                world.Backend.AdvanceStep();
                long before = GC.GetAllocatedBytesForCurrentThread();
                sim.Step(input);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                foreach (GameEvent e in sim.Events)
                {
                    groups += e.Kind == GameEventKind.GroupStarted ? 1 : 0;
                    deaths += e.Kind == GameEventKind.PlayerDied ? 1 : 0;
                }

                sim.ClearEvents();

                // Régime établi : à partir de l'arrivée du deuxième groupe, ce pas compris.
                if (groups >= 2)
                {
                    measured++;
                    total += allocated;
                    if (allocated > worst)
                    {
                        worst = allocated;
                        worstStep = sim.StepCount;
                    }
                }
            }

            _output.WriteLine(
                $"{mode} : {groups} groupes, {deaths} morts, pire pas {worst} octets (pas {worstStep}), moyenne {total / (double)measured:F1} octets par pas");
            Assert.True(groups >= 4, $"{groups} groupes seulement");
            Assert.True(worst <= MaxBytesPerStep, $"{worst} octets alloués au pas {worstStep}");
        }

        [Fact]
        public void A_player_death_empties_the_robot_system_and_the_next_group_reuses_its_buffers()
        {
            // Douze robots contre un joueur qui ne se défend pas : il meurt, récupère 60 s, rescanne.
            var world = new SimWorld(FakeWorldGeometry.Street(), start: new Vector3(0.1f, 1.6f, -8.1f));
            for (int group = 0; group < 3; group++)
            {
                world.Backend.QueueEncounter(new[]
                {
                    RobotType.Soldier, RobotType.Soldier, RobotType.Scout, RobotType.Brute, RobotType.Marksman, RobotType.Soldier,
                });
            }

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 120));
            Assert.Empty(world.Sim.Robots);

            long worst = 0;
            while (world.Count(GameEventKind.PlayerDied) < 2 && world.Sim.StepCount < SimWorld.Steps(400))
            {
                world.Backend.AdvanceStep();
                worst = Math.Max(worst, Allocated(() => world.Sim.Step(default)));
                world.Log.AddRange(world.Sim.Events);
                world.Sim.ClearEvents();
            }

            // Deuxième vie : nouveau scan, nouveau groupe, recherches de chemin, sans rien réallouer de gros.
            Assert.Equal(2, world.Count(GameEventKind.PlayerDied));
            Assert.Equal(2, world.Count(GameEventKind.GroupStarted));
            Assert.True(worst <= MaxBytesPerStep, $"{worst} octets alloués en un pas après la première mort");
        }

        [Fact]
        public void Reserved_pathfinders_allocate_nothing_when_searching()
        {
            FakeWorldGeometry street = FakeWorldGeometry.Street();
            var grid = new GridPathfinder(10000, 30f);
            var range = new RangePathfinder(10000, 30f);
            var path = new List<Vector3>(1024);
            var from = new Vector3(-3.9f, 0f, -11.9f);
            var to = new Vector3(3.9f, 0f, 11.9f);

            // Cinq tableaux de 301 × 301 entiers (rayon de 30 m, cases de 20 cm) et le tas : plus de 1,8 Mo chacun.
            Assert.True(Allocated(() => grid.Reserve(street)) > 1_800_000);
            Assert.True(Allocated(() => range.Reserve(street)) > 1_800_000);
            Assert.Equal(0, Allocated(() => grid.Reserve(street)));

            Assert.Equal(0, Allocated(() => Assert.True(grid.FindPath(street, from, to, path))));
            Assert.True(path.Count > 100);
            Assert.Equal(0, Allocated(() => Assert.True(range.FindPath(street, from, to, 2f, null, 1.3f, to + new Vector3(0f, 1.6f, 0f), path))));
            Assert.Equal(0, Allocated(() => Assert.True(range.FindPath(street, from + new Vector3(0f, 2f, 0f), to, 0f, 2f, -1f, default, path))));
            Assert.Throws<ArgumentNullException>(() => grid.Reserve(null!));
        }

        [Fact]
        public void Reading_a_robot_or_a_weapon_configuration_allocates_nothing()
        {
            BalanceConfig config = SimWorld.Config;
            _ = config.Robots[RobotType.Marksman];
            _ = config.Weapons[WeaponId.SniperRifle];

            long allocated = Allocated(() =>
            {
                for (int n = 0; n < 1000; n++)
                {
                    _ = config.Robots[RobotType.Marksman];
                    _ = config.Weapons[WeaponId.SniperRifle];
                }
            });

            Assert.Equal(0, allocated);
        }

        [Fact]
        public void Placing_a_group_with_kept_buffers_allocates_nothing_the_second_time()
        {
            FakeWorldGeometry street = FakeWorldGeometry.Street();
            var group = new List<EncounterRobot>();
            foreach (RobotType type in new[] { RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman, RobotType.Soldier, RobotType.Scout })
            {
                group.Add(new EncounterRobot { RobotId = (uint)group.Count + 1, Type = type });
            }

            var cameras = new List<Vector3> { street.PlayerPosition };
            var placed = new List<RobotPlacement>(16);
            var unplaced = new List<EncounterRobot>(16);
            var scratch = new SpawnPlacerScratch();
            var random = new SeededRandom(3);
            void Place()
            {
                placed.Clear();
                unplaced.Clear();
                SpawnPlacer.Place(SimWorld.Config, group, cameras, street, random, placed, unplaced, SpawnPlacer.DefaultMaxCandidates, scratch);
            }

            Place();
            Assert.Equal(6, placed.Count);

            // Seul reste l'objet de recherche de l'appel lui-même, de l'ordre de cent octets.
            Assert.InRange(Allocated(Place), 0, 256);
            Assert.Equal(6, placed.Count);
        }

        [Fact]
        public void Clear_removes_every_robot_without_event_and_keeps_the_system_usable()
        {
            var events = new List<RobotEvent>();
            var robots = new RobotSystem(SimWorld.Config.Robots, events);
            FakeWorldGeometry street = FakeWorldGeometry.Street();
            var players = new List<RobotPlayerView> { new RobotPlayerView("p1", new Vector3(0f, 1.6f, 0f), true) };
            var random = new SeededRandom(1);
            robots.Prepare(street);
            robots.Spawn(1, RobotType.Soldier, new Vector3(0.1f, 0f, 10.1f));
            robots.Spawn(2, RobotType.Scout, new Vector3(1.1f, 2f, 10.1f));
            for (int n = 0; n < 300; n++)
            {
                robots.Tick(1f / 30f, street, players, 1, random);
            }

            IReadOnlyList<Robot> list = robots.Robots;
            events.Clear();
            robots.Clear();

            Assert.Empty(robots.Robots);
            Assert.Same(list, robots.Robots);
            Assert.Empty(events);
            Assert.Null(robots.Find(1));

            // Le même identifiant resservi : robot neuf, en Arrivée, vie pleine, et le système tourne.
            Robot again = robots.Spawn(1, RobotType.Soldier, new Vector3(0.1f, 0f, 10.1f));
            Assert.Equal(RobotState.Arriving, again.State);
            Assert.Equal(100, again.Health);
            Assert.Empty(again.Path);
            for (int n = 0; n < 300; n++)
            {
                robots.Tick(1f / 30f, street, players, 1, random);
            }

            Assert.Contains(events, e => e.Kind == RobotEventKind.Fired && e.RobotId == 1);
        }
    }
}
