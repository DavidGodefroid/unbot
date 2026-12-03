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

        private static List<EncounterRobot> ComposeFor(FakeWorldGeometry world, SeededRandom random)
        {
            var robots = new List<EncounterRobot>();
            GroupComposer.Compose(Config, SpawnBudget.TierFor(Config.Spawn, world.PlayableArea), 12, 4, 3, false, random, robots);
            return robots;
        }

        /// <summary>Vérifie chaque règle de placement envers chaque caméra, sans passer par le placeur.</summary>
        internal static void AssertRules(FakeWorldGeometry world, List<RobotPlacement> placed, Vector3[] cameras, ulong seed)
        {
            foreach (RobotPlacement robot in placed)
            {
                RobotConfig type = Config.Robots[robot.Type];
                var ground = new Vector3(robot.Position.X, 0f, robot.Position.Z);
                Vector3 muzzle = type.Flies ? robot.Position : ground + new Vector3(0f, type.MuzzleHeightMeters, 0f);
                Vector3 top = type.Flies ? robot.Position + new Vector3(0f, type.BodyHeightMeters / 2f, 0f) : ground + new Vector3(0f, type.BodyHeightMeters, 0f);
                Assert.True(world.IsWalkable(ground));
                Assert.InRange(robot.Position.Y, type.Flies ? 1.5f : 0f, type.Flies ? 2.5f : 0f);
                Assert.DoesNotContain(placed, other => other.RobotId != robot.RobotId && other.Position.X == robot.Position.X && other.Position.Z == robot.Position.Z);
                foreach (Vector3 camera in cameras)
                {
                    float distance = Vector3.Distance(ground, new Vector3(camera.X, 0f, camera.Z));
                    bool visible = world.IsLineClear(muzzle, camera) || world.IsLineClear(top, camera);
                    Assert.True(distance >= 3f, $"graine {seed} : robot à {distance} m");
                    Assert.True(distance > 4f || !visible, $"graine {seed} : robot visible à {distance} m");
                }
            }
        }

        [Theory]
        [InlineData(false, 2)] // salon : un point caché derrière la bibliothèque, un visible à plus de 4 m
        [InlineData(true, 12)] // rue : tout le groupe trouve une place
        public void Robots_placed_in_a_fake_world_respect_every_rule(bool street, int minPlaced)
        {
            FakeWorldGeometry world = street ? FakeWorldGeometry.Street() : FakeWorldGeometry.LivingRoom();
            Vector3[] cameras = { world.PlayerPosition };
            for (ulong seed = 0; seed < 20; seed++)
            {
                var random = new SeededRandom(seed);
                List<EncounterRobot> robots = ComposeFor(world, random);
                var placed = new List<RobotPlacement>();
                var unplaced = new List<EncounterRobot>();

                SpawnPlacer.Place(Config, robots, cameras, world, random, placed, unplaced);

                Assert.Equal(robots.Count, placed.Count + unplaced.Count);
                Assert.True(placed.Count >= Math.Min(minPlaced, robots.Count), $"graine {seed} : {placed.Count} placés sur {robots.Count}");
                AssertRules(world, placed, cameras, seed);
            }
        }

        [Fact]
        public void In_the_street_a_teammate_counts_as_much_as_the_host()
        {
            FakeWorldGeometry street = FakeWorldGeometry.Street();
            var mate = new Vector3(3f, 1.6f, -6f);
            Vector3[] hostOnly = { street.PlayerPosition };
            Vector3[] both = { street.PlayerPosition, mate };
            int tooCloseWithoutMate = 0;
            for (ulong seed = 0; seed < 20; seed++)
            {
                var alone = new List<RobotPlacement>();
                var random = new SeededRandom(seed);
                SpawnPlacer.Place(Config, ComposeFor(street, random), hostOnly, street, random, alone, new List<EncounterRobot>());
                tooCloseWithoutMate += alone.Count(r => Vector3.Distance(new Vector3(r.Position.X, 0f, r.Position.Z), new Vector3(mate.X, 0f, mate.Z)) < 3f);

                var placed = new List<RobotPlacement>();
                random = new SeededRandom(seed);
                SpawnPlacer.Place(Config, ComposeFor(street, random), both, street, random, placed, new List<EncounterRobot>());

                Assert.NotEmpty(placed);
                AssertRules(street, placed, both, seed);
            }

            // Sans le coéquipier dans la liste, des robots tombaient à moins de 3 m de lui : le test mord.
            Assert.True(tooCloseWithoutMate > 0);
        }

        [Fact]
        public void A_scout_never_spawns_above_or_inside_a_low_ceiling()
        {
            // Dalle entre 2,2 et 2,4 m sur tout le salon : l'intervalle de vol (1,5 à 2,5 m) la traverse.
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            room.AddBox(new Vector3(-2.4f, 2.2f, -2.6f), new Vector3(2.4f, 2.4f, 2.6f));
            Vector3[] cameras = { room.PlayerPosition };
            int scouts = 0;
            for (ulong seed = 0; seed < 200; seed++)
            {
                List<EncounterRobot> robots = Enumerable.Range(1, 3).Select(i => new EncounterRobot { RobotId = (uint)i, Type = RobotType.Scout }).ToList();
                var placed = new List<RobotPlacement>();

                SpawnPlacer.Place(Config, robots, cameras, room, new SeededRandom(seed), placed, new List<EncounterRobot>());

                scouts += placed.Count;
                AssertRules(room, placed, cameras, seed);
                Assert.All(placed, scout => Assert.True(scout.Position.Y + 0.2f < 2.2f, $"graine {seed} : Éclaireur à {scout.Position.Y} m"));
            }

            Assert.True(scouts >= 200, $"{scouts} Éclaireurs placés");
        }

        [Fact]
        public void Search_cost_is_bounded_and_the_living_room_places_as_many_robots_as_before()
        {
            // Mesuré sur 20 graines, appels du placeur à IsLineClear par groupe :
            // rue 9 351 en moyenne avant la borne (tous les points, sans limite de distance), 1 546 après (1 887 au plus) ;
            // salon 111 avant, 98 après, et 40 robots placés sur 106 dans les deux cas.
            int placedInLivingRoom = 0;
            for (ulong seed = 0; seed < 20; seed++)
            {
                foreach (bool isStreet in new[] { false, true })
                {
                    FakeWorldGeometry world = isStreet ? FakeWorldGeometry.Street() : FakeWorldGeometry.LivingRoom();
                    var counting = new CountingGeometry(world);
                    var random = new SeededRandom(seed);
                    var placed = new List<RobotPlacement>();

                    SpawnPlacer.Place(Config, ComposeFor(world, random), new[] { world.PlayerPosition }, counting, random, placed, new List<EncounterRobot>());

                    Assert.InRange(counting.Queries.Count, 1, 2);
                    Assert.All(counting.Queries, query => Assert.Equal((12f, 256), (query.MaxDistance, query.MaxResults)));
                    Assert.True(counting.LineClearCalls <= 2500, $"graine {seed} : {counting.LineClearCalls} appels");
                    placedInLivingRoom += isStreet ? 0 : placed.Count;
                }
            }

            Assert.Equal(40, placedInLivingRoom);
        }

        [Fact]
        public void Pickups_in_the_living_room_land_three_to_eight_metres_away_on_the_floor()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            var scratch = new List<Vector3>();
            float nearest = float.MaxValue;
            float farthest = 0f;
            for (ulong seed = 0; seed < 50; seed++)
            {
                Assert.True(PickupPlacement.TryFindPoint(Config.Pickups, room.PlayerPosition, room, new SeededRandom(seed), scratch, out Vector3 point));
                Assert.True(room.IsWalkable(point));
                Assert.Equal(0f, point.Y);
                float distance = Vector3.Distance(point, new Vector3(room.PlayerPosition.X, 0f, room.PlayerPosition.Z));
                Assert.InRange(distance, 3f, 8f);
                nearest = Math.Min(nearest, distance);
                farthest = Math.Max(farthest, distance);
            }

            // La distance de départ est tirée dans l'intervalle : la pièce sert jusqu'au fond (4,6 m au plus ici),
            // pas seulement l'anneau des points les plus proches.
            Assert.True(nearest < 3.3f && farthest > 4f, $"de {nearest} à {farthest} m");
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
            Assert.Equal(2, geometry.Queries.Count);

            director.Tick(0.5f, players, geometry, random, events);
            Assert.Equal(PickupType.Medkit, Assert.Single(events).Type);
        }
    }
}
