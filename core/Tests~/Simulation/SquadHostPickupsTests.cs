using System;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Squad
{
    /// <summary>Objets du groupe en escouade (section 2, annexe A, « Objets ») : pose des objets de la composition,
    /// trousses et caisses de munitions proposées par l'hôte, jamais refusées par le serveur (placement.go).</summary>
    public partial class SquadHostPickupsTests
    {
        // balance/pickups.json
        private const int HealthBelow = 60;
        private const float MedkitInterval = 45f;
        private const float OutdoorMin = 15f;
        private const float OutdoorMax = 50f;
        private const float Margin = 1f; // PickupLatencyMarginSeconds par défaut

        private static readonly PickupData Crate = new PickupData { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = WeaponId.AssaultRifle };

        [Fact]
        public void Composition_crate_is_placed_once_like_in_solo_around_the_host()
        {
            SquadHostWorld world = Encounter(Crate);
            world.Step();

            PickupData placed = Assert.Single(world.Placements.Single().Pickups);
            Assert.Equal((1u, PickupType.WeaponCrate, WeaponId.AssaultRifle), (placed.PickupId, placed.Type, placed.Weapon));
            AssertAround(world, placed.Position, world.Seats[0].CameraPosition);
            world.Step(SquadHostWorld.Steps(5f));
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter, new PickupData { PickupId = 1, Type = PickupType.WeaponCrate, Position = placed.Position }));
            world.Step(SquadHostWorld.Steps(5f));
            Assert.Single(world.Placements);

            SquadHostWorld migrated = Encounter(new PickupData { PickupId = 1, Type = PickupType.WeaponCrate, Position = placed.Position });
            migrated.Step(SquadHostWorld.Steps(5f));
            Assert.Empty(migrated.Placements);
        }

        [Fact]
        public void Nothing_is_placed_outside_the_encounter_nor_without_a_seat_in_play()
        {
            SquadHostWorld world = World();
            Hurt(world, 2, HealthBelow - 1);
            world.Sim.ApplyWave(Wave(1, MatchPhase.Scanning, Crate));
            world.Step();
            world.Sim.ApplyWave(Wave(1, MatchPhase.Intermission, Crate));
            world.Step(SquadHostWorld.Steps(5f));
            Assert.All(world.Placements, p => Assert.Empty(p.Pickups));

            SquadHostWorld empty = World();
            for (uint seat = 1; seat <= 4; seat++)
            {
                empty.Set(seat, connected: seat % 2 == 0, status: seat % 2 == 0 ? PlayerStatus.Paused : PlayerStatus.Alive);
            }

            empty.Sim.ApplyWave(Wave(1, MatchPhase.Scanning));
            empty.Sim.ApplyWave(Wave(1, MatchPhase.Encounter, Crate));
            empty.Step(SquadHostWorld.Steps(5f));
            Assert.Empty(empty.Placements);
        }

        [Theory]
        [InlineData(HealthBelow - 1, PlayerStatus.Alive, true, true)]
        [InlineData(HealthBelow, PlayerStatus.Alive, true, false)]
        [InlineData(HealthBelow - 1, PlayerStatus.Downed, true, false)]
        [InlineData(HealthBelow - 1, PlayerStatus.Paused, true, false)]
        [InlineData(HealthBelow - 1, PlayerStatus.Alive, false, false)]
        public void Medkit_is_proposed_near_a_connected_living_player_under_the_threshold(int health, PlayerStatus status, bool connected, bool proposed)
        {
            SquadHostWorld world = Encounter(Crate);
            Hurt(world, 3, health, status, connected);
            world.Step();

            PickupData[] medkits = world.Placements.SelectMany(p => p.Pickups).Where(p => p.Type == PickupType.Medkit).ToArray();
            Assert.Equal(proposed ? 1 : 0, medkits.Length);
            if (proposed)
            {
                Assert.Equal(2u, medkits[0].PickupId); // au-dessus de la caisse d'arme 1
                AssertAround(world, medkits[0].Position, world.Seats[2].CameraPosition);
            }
        }

        [Fact]
        public void Medkit_is_placed_around_the_hurt_player_not_the_host()
        {
            var corridor = new FakeWorldGeometry(-20f, -1f, 20f, 1f); // 80 m² : intérieur, 3 à 8 m
            var world = new SquadHostWorld(geometry: corridor);
            world.Seats[0] = new SquadSeatState(1, "user1", true, PlayerStatus.Alive, new Vector3(-15f, 1.6f, 0f), 100);
            world.Seats[2] = new SquadSeatState(3, "user3", true, PlayerStatus.Alive, new Vector3(15f, 1.6f, 0f), 10);
            world.Sim.ApplyWave(Wave(1, MatchPhase.Scanning));
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter));
            world.Step();
            Vector3 medkit = world.Placements.Single().Pickups.Single().Position;
            Assert.InRange(Math.Abs(medkit.X - 15f), 3f, 8f);
        }

        [Fact]
        public void Unknown_health_or_reserve_proposes_nothing()
        {
            var world = new SquadHostWorld(); // sièges sans vie ni réserve connues
            world.Sim.ApplyWave(Wave(1, MatchPhase.Scanning));
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter));
            world.Step(SquadHostWorld.Steps(5f));
            Assert.Empty(world.Placements);
            Assert.Null(world.Seats[0].Health);
        }

        [Fact]
        public void One_medkit_at_a_time_and_the_interval_counts_from_the_last_one()
        {
            SquadHostWorld world = Encounter();
            Hurt(world, 2, 10);
            world.Step();
            PickupData first = Assert.Single(world.Placements.Single().Pickups);
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter, first));
            world.Step(SquadHostWorld.Steps(MedkitInterval + Margin + 5f));
            Assert.Single(world.Placements); // maximum actif : la première est toujours là

            world.Sim.ApplyPickupGranted(new PickupGrantedMessage { PickupId = first.PickupId, Seat = 2 });
            world.Step();
            Assert.Equal(2, world.Placements.Count);

            world.Sim.ApplyPickupGranted(new PickupGrantedMessage { PickupId = world.Placements[1].Pickups[0].PickupId, Seat = 2 });
            int steps = SquadHostWorld.Steps(MedkitInterval + Margin);
            world.Step(steps - 1);
            Assert.Equal(2, world.Placements.Count);
            world.Step();
            Assert.Equal(3, world.Placements.Count);
            Assert.Equal(new uint[] { 1, 2, 3 }, world.Placements.Select(p => p.Pickups[0].PickupId));
        }

        private static SquadHostWorld World(ulong seed = 7)
        {
            var world = new SquadHostWorld(seed: seed);
            for (uint seat = 1; seat <= 4; seat++)
            {
                Hurt(world, seat, 100);
            }

            return world;
        }

        private static SquadHostWorld Encounter(params PickupData[] pickups)
        {
            SquadHostWorld world = World();
            world.Sim.ApplyWave(Wave(1, MatchPhase.Scanning));
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter, pickups));
            return world;
        }

        private static WaveStateMessage Wave(uint wave, MatchPhase phase, params PickupData[] pickups)
        {
            WaveStateMessage state = SquadHostWorld.Wave(wave, phase, 3);
            state.Pickups = pickups;
            return state;
        }

        private static void Hurt(SquadHostWorld world, uint seat, int health, PlayerStatus status = PlayerStatus.Alive, bool connected = true)
        {
            SquadSeatState old = world.Seats[(int)seat - 1];
            world.Seats[(int)seat - 1] = new SquadSeatState(seat, old.UserId, connected, status, old.CameraPosition, health);
        }

        /// <summary>Sol nu de 40 × 40 m : extérieur, 15 à 50 m à l'horizontale du joueur, sur une case praticable.</summary>
        private static void AssertAround(SquadHostWorld world, Vector3 point, Vector3 camera)
        {
            float distance = Vector2.Distance(new Vector2(point.X, point.Z), new Vector2(camera.X, camera.Z));
            Assert.InRange(distance, OutdoorMin, OutdoorMax);
            Assert.True(world.Geometry.IsWalkable(point));
        }
    }
}
