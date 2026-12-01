using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Session longue dans la rue : invariants vérifiés à chaque pas, coût d'un pas.</summary>
    public class LongSessionTests
    {
        private static readonly RobotType[] Dozen =
        {
            RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman,
            RobotType.Soldier, RobotType.Scout, RobotType.Soldier, RobotType.Brute,
            RobotType.Scout, RobotType.Soldier, RobotType.Marksman, RobotType.Soldier,
        };

        private readonly ITestOutputHelper _output;

        public LongSessionTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>Rue de la spec, joueur à un bout : à 15 m et plus, il reste du sol pour les objets
        /// (règle d'extérieur, section 2).</summary>
        private static SimWorld Street(ulong seed)
        {
            return new SimWorld(FakeWorldGeometry.Street(), seed, start: new Vector3(0.1f, 1.6f, -8.1f));
        }

        private static int Alive(GameSimulation sim) => sim.Robots.Count(robot => robot.State != RobotState.Destroyed);

        [Fact]
        public void Thirty_minutes_in_the_street_keep_every_invariant()
        {
            SimWorld world = Street(seed: 4);
            GameSimulation sim = world.Sim;
            int maxAlive = 0;
            world.AfterStep = () =>
            {
                Assert.InRange(sim.Health, 0, 100);
                Assert.InRange(sim.HealthExact, 0f, 100f);
                foreach (WeaponConfig weapon in SimWorld.Config.Weapons.All)
                {
                    Assert.InRange(sim.MagazineOf(weapon.Id), 0, weapon.Magazine);
                    Assert.InRange(sim.ReserveOf(weapon.Id) ?? 0, 0, weapon.ReserveMax ?? 0);
                }

                // Section 4 : 12 robots au maximum, lu dans la configuration.
                maxAlive = Math.Max(maxAlive, Alive(sim));
                Assert.True(sim.Robots.Count <= SimWorld.Config.Safety.MaxRobotsOnScreen);
                foreach (Robot robot in sim.Robots)
                {
                    Assert.True(robot.Config.Flies || world.Geometry.IsWalkable(robot.Position), $"robot {robot.Id} hors du sol praticable");
                }

                foreach (GameEvent e in sim.Events)
                {
                    if (e.Kind == GameEventKind.PlayerDamaged)
                    {
                        // Pilier 2 : aucun tir appliqué à travers la géométrie réelle.
                        Assert.True(world.Geometry.IsLineClear(e.Position, world.Pose.Position), "dégât reçu avec la ligne coupée");
                    }
                    else if (e.Kind == GameEventKind.PlayerDied)
                    {
                        Assert.Equal(0, sim.StreakScore);
                        Assert.Equal(0, sim.StreakKills);
                        Assert.Equal(GameState.Recovering, sim.State);
                    }
                }

                if (sim.State != GameState.Combat)
                {
                    Assert.Empty(sim.Robots);
                }
            };

            world.Play(SimWorld.Steps(30 * 60));

            List<GameEvent> deaths = world.Of(GameEventKind.PlayerDied);
            List<GameEvent> recoveries = world.Of(GameEventKind.PlayerRecovered);
            int destroyedGroups = world.Of(GameEventKind.GroupEnded).Count(e => e.Flag);
            _output.WriteLine(
                $"groupes={world.Count(GameEventKind.GroupStarted)} détruits={destroyedGroups} morts={deaths.Count} objets={sim.PickupsCollected} "
                + $"robots détruits={world.Count(GameEventKind.RobotDestroyed)} tirs={world.Count(GameEventKind.PlayerShot)} niveau={sim.Level} "
                + $"meilleure série={sim.BestStreakScore} robots vivants max={maxAlive} non placés={sim.UnplacedRobotsTotal}");

            // Plusieurs groupes enchaînés, au moins une mort suivie de 60 s de récupération, au moins un objet ramassé.
            Assert.True(destroyedGroups >= 5);
            Assert.NotEmpty(deaths);
            Assert.NotEmpty(recoveries);
            Assert.Equal(deaths[0].Step + 1800, recoveries[0].Step);
            Assert.True(sim.PickupsCollected >= 1);
            Assert.Equal(12, maxAlive);
            Assert.Equal(0, sim.DroppedEventCount);

            // Section 7 : rappel de pause après 30 minutes de jeu continu.
            GameEvent reminder = Assert.Single(world.Of(GameEventKind.BreakReminder));
            Assert.Equal(54000u, reminder.Step);
            Assert.Equal(30, reminder.Amount);

            // Tous les résumés sont jugés vraisemblables, et la prédiction locale égale le crédit du serveur.
            Assert.Equal(0, world.Count(GameEventKind.PlayingOffline));
            Assert.Equal(0, world.Backend.Rejections);
            Assert.Equal(world.Backend.Summaries.Count, world.Count(GameEventKind.RewardReceived) + world.Backend.PendingResponses);
            Assert.Equal(world.Backend.TotalXp + (sim.TotalXp - sim.ConfirmedXp), sim.TotalXp);
            Assert.Equal(world.Backend.Level, sim.LastReward!.Level);
        }

        [Fact]
        public void A_step_with_12_robots_costs_far_less_than_its_33_milliseconds()
        {
            // Douze robots de tous les types à chaque groupe, face à un joueur trop maladroit pour en
            // détruire beaucoup : il meurt, récupère, et le groupe suivant arrive.
            SimWorld world = Street(seed: 4);
            world.PlayerOptions = new SimulatedPlayerOptions { AimErrorDegrees = 30f };
            for (int group = 0; group < 8; group++)
            {
                world.Backend.QueueEncounter(Dozen);
            }

            GameSimulation sim = world.Sim;
            var ticks = new List<long>();
            var bytes = new List<long>();
            for (int i = 0; i < SimWorld.Steps(8 * 60); i++)
            {
                PlayerInput input = world.Player.Next();
                world.Backend.AdvanceStep();
                bool measured = Alive(sim) == 12;
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long started = Stopwatch.GetTimestamp();
                sim.Step(input);
                long elapsed = Stopwatch.GetTimestamp() - started;
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                sim.ClearEvents();
                if (measured && Alive(sim) == 12)
                {
                    ticks.Add(elapsed);
                    bytes.Add(allocated);
                }
            }

            Assert.True(ticks.Count >= 1000, $"seulement {ticks.Count} pas avec 12 robots");
            double toMs = 1000.0 / Stopwatch.Frequency;
            double mean = ticks.Average() * toMs;
            bytes.Sort();
            _output.WriteLine(
                $"{ticks.Count} pas avec 12 robots vivants : moyenne {mean:F3} ms, maximum {ticks.Max() * toMs:F3} ms ; "
                + $"octets alloués par pas : moyenne {bytes.Average():F0}, médiane {bytes[bytes.Count / 2]}, maximum {bytes[^1]}, "
                + $"pas sans allocation {bytes.Count(b => b == 0) * 100 / bytes.Count} %");

            // Borne large : le budget d'un pas à 30 Hz est de 33 ms, sur un téléphone bien plus lent que cette machine.
            Assert.True(mean < 5.0, $"moyenne {mean:F3} ms");
        }
    }
}
