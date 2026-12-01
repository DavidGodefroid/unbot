using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Spawning;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>
    /// Vecteurs figés avec le générateur de référence (<see cref="SeededRandom"/>, PCG32, flux par
    /// défaut) et essais contre les mondes de <see cref="FakeWorldGeometry"/>.
    /// </summary>
    public class ReferenceTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        /// <summary>
        /// Vecteurs à reprendre par le serveur Go : <c>EncounterGenerator.Generate</c> avec
        /// <c>new SeededRandom(graine)</c>, pistolet seul débloqué.
        /// Graine, surface, menace, niveau, groupes détruits, joueurs → robots dans l'ordre des
        /// identifiants 1..n, puis arme de la caisse (« - » sans caisse).
        /// </summary>
        [Theory]
        [InlineData(1UL, 12f, 1, 1, 0, 1, "SOLDIER SCOUT", "-")]
        [InlineData(2UL, 12f, 2, 1, 0, 1, "SOLDIER SCOUT", "-")]
        [InlineData(3UL, 50f, 1, 1, 0, 1, "SOLDIER SCOUT SOLDIER SCOUT", "-")]
        [InlineData(4UL, 50f, 2, 3, 2, 1, "SCOUT SOLDIER SOLDIER SCOUT SOLDIER SCOUT", "-")]
        [InlineData(5UL, 50f, 3, 1, 0, 2, "SCOUT SCOUT SCOUT MARKSMAN SCOUT MARKSMAN", "-")]
        [InlineData(6UL, 150f, 1, 4, 0, 1, "SOLDIER BRUTE SOLDIER SOLDIER SCOUT SCOUT", "-")]
        [InlineData(7UL, 150f, 5, 20, 10, 4, "SOLDIER SCOUT BRUTE SCOUT MARKSMAN SOLDIER SCOUT SOLDIER BRUTE SCOUT MARKSMAN SOLDIER", "-")]
        [InlineData(9223372036854775807UL, 150f, 2, 2, 3, 3, "SCOUT SOLDIER BRUTE SCOUT SOLDIER SOLDIER SOLDIER SCOUT SOLDIER BRUTE BRUTE SCOUT", "-")]
        // Avec caisse d'arme : le premier robot est le Soldat de garde.
        [InlineData(1234567890UL, 34.5f, 3, 5, 1, 1, "SOLDIER SOLDIER MARKSMAN SCOUT SCOUT", "SNIPER_RIFLE")]
        [InlineData(0UL, 50f, 2, 2, 0, 1, "SOLDIER SCOUT SOLDIER SCOUT SCOUT", "ASSAULT_RIFLE")]
        [InlineData(22UL, 50f, 2, 2, 0, 1, "SOLDIER SOLDIER SOLDIER SCOUT", "SNIPER_RIFLE")]
        public void Encounter_vectors_with_the_reference_generator(
            ulong seed, float area, int threat, int level, int groups, int players, string robots, string crate)
        {
            Encounter encounter = EncounterGenerator.Generate(
                Config, seed, area, threat, level, groups, players, new[] { WeaponId.Pistol }, new SeededRandom(seed));

            Assert.Equal(robots, string.Join(" ", encounter.Robots.Select(r => BalanceNode.JsonName(r.Type))));
            Assert.Equal(crate, encounter.Pickups.Count == 0 ? "-" : BalanceNode.JsonName(encounter.Pickups[0].Weapon!.Value));
        }

        [Theory]
        [InlineData(false, 2)] // salon : un point caché derrière la bibliothèque, un visible à plus de 4 m
        [InlineData(true, 12)] // rue : tout le groupe trouve une place
        public void Robots_placed_in_a_fake_world_respect_every_rule(bool street, int minPlaced)
        {
            FakeWorldGeometry world = street ? FakeWorldGeometry.Street() : FakeWorldGeometry.LivingRoom();
            Vector3 camera = world.PlayerPosition;
            for (ulong seed = 0; seed < 20; seed++)
            {
                var random = new SeededRandom(seed);
                var robots = new List<EncounterRobot>();
                GroupComposer.Compose(Config, SpawnBudget.TierFor(Config.Spawn, world.PlayableArea), 12, 4, 3, false, random, robots);
                var placed = new List<RobotPlacement>();
                var unplaced = new List<EncounterRobot>();

                SpawnPlacer.Place(Config, robots, camera, world, random, placed, unplaced);

                Assert.Equal(robots.Count, placed.Count + unplaced.Count);
                Assert.True(placed.Count >= Math.Min(minPlaced, robots.Count), $"graine {seed} : {placed.Count} placés sur {robots.Count}");
                foreach (RobotPlacement robot in placed)
                {
                    RobotConfig type = Config.Robots[robot.Type];
                    var ground = new Vector3(robot.Position.X, 0f, robot.Position.Z);
                    float distance = Vector3.Distance(ground, new Vector3(camera.X, 0f, camera.Z));
                    float probe = type.Flies ? robot.Position.Y : type.MuzzleHeightMeters;
                    Assert.True(world.IsWalkable(ground));
                    Assert.True(distance >= 3f, $"graine {seed} : robot à {distance} m");
                    Assert.True(distance > 4f || !world.IsLineClear(ground + new Vector3(0f, probe, 0f), camera), $"graine {seed} : robot visible à {distance} m");
                    Assert.InRange(robot.Position.Y, type.Flies ? 1.5f : 0f, type.Flies ? 2.5f : 0f);
                    Assert.DoesNotContain(placed, other => other.RobotId != robot.RobotId && other.Position.X == robot.Position.X && other.Position.Z == robot.Position.Z);
                }
            }
        }

        [Fact]
        public void Pickups_in_the_living_room_land_three_to_eight_metres_away_on_the_floor()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            var scratch = new List<Vector3>();
            for (ulong seed = 0; seed < 50; seed++)
            {
                Assert.True(PickupPlacement.TryFindPoint(Config.Pickups, room.PlayerPosition, room, new SeededRandom(seed), scratch, out Vector3 point));
                Assert.True(room.IsWalkable(point));
                Assert.Equal(0f, point.Y);
                Assert.InRange(Vector3.Distance(point, new Vector3(room.PlayerPosition.X, 0f, room.PlayerPosition.Z)), 3f, 8f);
            }
        }

        [Fact]
        public void Pickups_in_the_street_follow_the_outdoor_rule()
        {
            // Rue de 8 × 24 m : plus de 100 m² jouables, donc 15 à 50 m. Du milieu de la chaussée,
            // aucun point n'est assez loin ; d'un bout de la rue, si.
            FakeWorldGeometry street = FakeWorldGeometry.Street();
            var scratch = new List<Vector3>();
            Assert.True(PickupPlacement.IsOutdoor(Config.Pickups, street.PlayableArea));
            Assert.False(PickupPlacement.TryFindPoint(Config.Pickups, street.PlayerPosition, street, new SeededRandom(1), scratch, out _));

            street.PlayerPosition = new Vector3(0f, 1.6f, -11f);
            for (ulong seed = 0; seed < 50; seed++)
            {
                Assert.True(PickupPlacement.TryFindPoint(Config.Pickups, street.PlayerPosition, street, new SeededRandom(seed), scratch, out Vector3 point));
                Assert.True(street.IsWalkable(point));
                Assert.InRange(Vector3.Distance(point, new Vector3(0f, 0f, -11f)), 15f, 50f);
            }
        }

        [Fact]
        public void A_failed_placement_is_retried_after_the_constructor_interval()
        {
            var director = new PickupDirector(Config, placementRetrySeconds: 2f);
            var geometry = new TestGeometry();
            var events = new List<PickupEvent>();
            var players = new[] { new PickupPlayerState { Health = 40 } };
            var random = new SeededRandom(1);

            director.Tick(0.5f, players, geometry, random, events);
            geometry.SpawnPoints.Add(new Vector3(5f, 0f, 0f));
            for (int i = 0; i < 3; i++)
            {
                director.Tick(0.5f, players, geometry, random, events);
            }

            Assert.Empty(events);
            Assert.Single(geometry.Queries);

            director.Tick(0.5f, players, geometry, random, events);
            Assert.Equal(PickupType.Medkit, Assert.Single(events).Type);
        }
    }
}
