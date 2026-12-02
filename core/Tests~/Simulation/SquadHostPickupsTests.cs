using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.Squad
{
    /// <summary>Objets du groupe en escouade (section 2, annexe A, « Objets ») : pose des objets de la composition,
    /// trousses et caisses de munitions proposées par l'hôte, jamais refusées par le serveur (placement.go).</summary>
    public class SquadHostPickupsTests
    {
        // balance/pickups.json
        private const int HealthBelow = 60;
        private const float ReserveBelow = 0.25f;
        private const float MedkitInterval = 45f;
        private const float Despawn = 120f;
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

        [Fact]
        public void Host_discovering_an_encounter_waits_a_whole_interval_before_its_first_medkit()
        {
            SquadHostWorld world = World();
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter));
            Hurt(world, 1, 10);
            world.Step(SquadHostWorld.Steps(MedkitInterval + Margin) - 1);
            Assert.Empty(world.Placements);
            world.Step();
            Assert.Single(world.Placements);
        }

        [Fact]
        public void Unconfirmed_proposal_counts_until_despawn_plus_margin()
        {
            SquadHostWorld world = Encounter();
            Hurt(world, 1, 10);
            world.Step();
            world.Step(SquadHostWorld.Steps(Despawn + Margin) - 1);
            Assert.Single(world.Placements);
            world.Step();
            Assert.Equal(2, world.Placements.Count);
        }

        [Theory]
        [InlineData(ReserveBelow - 0.01f, true)]
        [InlineData(ReserveBelow, false)]
        public void Ammo_crate_is_proposed_when_the_known_reserve_is_low_one_at_a_time(float fraction, bool proposed)
        {
            SquadHostWorld world = Encounter();
            SquadSeatState host = world.Seats[0];
            world.Seats[0] = new SquadSeatState(1, host.UserId, true, PlayerStatus.Alive, host.CameraPosition, 100, fraction);
            world.Step(SquadHostWorld.Steps(10f));

            PickupData[] crates = world.Placements.SelectMany(p => p.Pickups).ToArray();
            Assert.Equal(proposed ? 1 : 0, crates.Length);
            Assert.All(crates, c => Assert.Equal(PickupType.AmmoCrate, c.Type));
            Assert.All(crates, c => AssertAround(world, c.Position, host.CameraPosition));
            if (proposed)
            {
                world.Sim.ApplyPickupGranted(new PickupGrantedMessage { PickupId = crates[0].PickupId });
                world.Step();
                Assert.Equal(2, world.Placements.Count);
            }
        }

        [Fact]
        public void New_wave_forgets_proposals_and_restarts_identifiers()
        {
            SquadHostWorld world = Encounter();
            Hurt(world, 1, 10);
            SquadSeatState host = world.Seats[0];
            world.Seats[0] = new SquadSeatState(1, host.UserId, true, PlayerStatus.Alive, host.CameraPosition, 10, 0f);
            world.Step();
            Assert.Equal(new uint[] { 1, 2 }, world.Placements[0].Pickups.Select(p => p.PickupId));
            Assert.Equal(2, world.Sim.ActivePickups.Count);

            world.Sim.ApplyWave(Wave(2, MatchPhase.Encounter));
            Assert.Empty(world.Sim.ActivePickups);
            world.Step();
            Assert.Equal(new uint[] { 1 }, world.Placements[1].Pickups.Select(p => p.PickupId)); // caisse ; trousse : intervalle
        }

        [Fact]
        public void Latency_margin_is_validated()
        {
            SquadHostWorld world = World();
            world.Sim.PickupLatencyMarginSeconds = 0.0;
            Assert.Equal(0.0, world.Sim.PickupLatencyMarginSeconds);
            Assert.Throws<ArgumentOutOfRangeException>(() => world.Sim.PickupLatencyMarginSeconds = -0.1);
            Assert.Throws<ArgumentOutOfRangeException>(() => world.Sim.PickupLatencyMarginSeconds = double.NaN);
            Assert.Throws<ArgumentNullException>(() => world.Sim.ApplyPickupGranted(null!));
        }

        [Fact]
        public void Ten_minutes_against_the_server_rules_are_never_refused_and_deterministic()
        {
            (int refused, string trace, int medkits, int crates) = PlayAgainstServer(seed: 11);
            Assert.Equal(0, refused);
            Assert.True(medkits >= 5 && crates >= 5, $"{medkits} trousses, {crates} caisses");
            Assert.Equal(trace, PlayAgainstServer(seed: 11).Trace);
        }

        /// <summary>Hôte et serveur (règles de placement.go, retrait à 120 s, ramassages) reliés par des délais
        /// variables ; la vie et la réserve sont celles connues de l'hôte à l'envoi.</summary>
        private static (int Refused, string Trace, int Medkits, int Crates) PlayAgainstServer(ulong seed)
        {
            SquadHostWorld world = World(seed);
            var server = new Dictionary<uint, (PickupData Msg, double PlacedAt)>();
            var toServer = new List<(double At, PlacementReportMessage Report, SquadSeatState[] Seats)>();
            var toHost = new List<(double At, IMatchMessage Message)>();
            var rng = new Random(5);
            double lastMedkit = double.NaN;
            int refused = 0;
            var trace = new List<string>();
            world.Sim.ApplyWave(Wave(1, MatchPhase.Encounter, Crate));
            server[1] = (Crate, double.NaN);
            for (int step = 0; step < SquadHostWorld.Steps(600f); step++)
            {
                double now = step * SquadHostWorld.Dt;
                if (step % SquadHostWorld.Steps(3f) == 0)
                {
                    int n = rng.Next(4);
                    SquadSeatState s = world.Seats[n];
                    world.Seats[n] = new SquadSeatState(s.Seat, s.UserId, true, PlayerStatus.Alive, s.CameraPosition, rng.Next(30, 101), n == 0 ? (float)rng.NextDouble() : (float?)null);
                }

                foreach (var (_, message) in toHost.Where(m => m.At <= now).ToArray())
                {
                    if (message is WaveStateMessage wave)
                    {
                        world.Sim.ApplyWave(wave);
                    }
                    else
                    {
                        world.Sim.ApplyPickupGranted((PickupGrantedMessage)message);
                    }
                }

                toHost.RemoveAll(m => m.At <= now);
                world.Step();
                if (world.Sim.Placement != null)
                {
                    toServer.Add((now + (rng.NextDouble() * 0.5), world.Sim.Placement, world.Seats.ToArray()));
                    trace.AddRange(world.Sim.Placement.Pickups.Select(p => $"{step}:{p.PickupId}:{p.Type}:{p.Position}"));
                }

                bool changed = false;
                foreach (var (_, report, seats) in toServer.Where(r => r.At <= now).OrderBy(r => r.At).ToArray())
                {
                    foreach (PickupData item in report.Pickups)
                    {
                        if (server.TryGetValue(item.PickupId, out var known))
                        {
                            server[item.PickupId] = (new PickupData { PickupId = item.PickupId, Type = known.Msg.Type, Weapon = known.Msg.Weapon, Position = item.Position }, double.IsNaN(known.PlacedAt) ? now : known.PlacedAt);
                        }
                        else if (Admit(item.Type, now, seats, server, ref lastMedkit))
                        {
                            server[item.PickupId] = (item, now);
                        }
                        else
                        {
                            refused++;
                        }

                        changed = true;
                    }
                }

                toServer.RemoveAll(r => r.At <= now);
                foreach (uint id in server.Keys.ToArray())
                {
                    double placedAt = server[id].PlacedAt;
                    if (!double.IsNaN(placedAt) && (now - placedAt >= Despawn || (id > 1 && rng.Next(900) == 0)))
                    {
                        server.Remove(id);
                        changed = changed || now - placedAt >= Despawn;
                        if (now - placedAt < Despawn)
                        {
                            toHost.Add((now + 0.2, new PickupGrantedMessage { PickupId = id, Seat = 1 }));
                        }
                    }
                }

                if (changed)
                {
                    toHost.Add((now + 0.2, Wave(1, MatchPhase.Encounter, server.OrderBy(p => p.Key).Select(p => p.Value.Msg).ToArray())));
                }
            }

            return (refused, string.Join(";", trace), trace.Count(t => t.Contains("Medkit")), trace.Count(t => t.Contains("AmmoCrate")));
        }

        /// <summary>admitPickup de server/internal/squad/placement.go.</summary>
        private static bool Admit(PickupType kind, double now, SquadSeatState[] seats, Dictionary<uint, (PickupData Msg, double PlacedAt)> pickups, ref double lastMedkit)
        {
            int active = pickups.Values.Count(p => p.Msg.Type == kind);
            bool need = seats.Any(s => s.Connected && s.Status == PlayerStatus.Alive
                && (kind == PickupType.Medkit ? s.Health < HealthBelow : s.AmmoReserveFraction < ReserveBelow));
            if (kind == PickupType.Medkit)
            {
                bool ok = need && active < 1 && (double.IsNaN(lastMedkit) || now - lastMedkit >= MedkitInterval);
                lastMedkit = ok ? now : lastMedkit;
                return ok;
            }

            return kind == PickupType.AmmoCrate && need && active < 1;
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
