using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Section 2 (« Vie, soin, mort ») et annexe A (« Objets »). Pas de 0,5 s, exact en flottant.</summary>
    public class PickupDirectorTests
    {
        private const float Step = 0.5f;

        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static readonly Vector3 Spot = new Vector3(5f, 0f, 0f);

        private readonly PickupDirector _director = new PickupDirector(Config);
        private readonly TestGeometry _geometry = new TestGeometry();
        private readonly TestRandom _random = new TestRandom(3);
        private readonly List<PickupEvent> _events = new List<PickupEvent>();
        private readonly List<PickupPlayerState> _players = new List<PickupPlayerState>
        {
            new PickupPlayerState { Health = 100, Position = new Vector3(0f, 1.4f, 0f), UnlockedWeapons = new[] { WeaponId.Pistol } },
        };

        public PickupDirectorTests()
        {
            _geometry.SpawnPoints.Add(Spot);
        }

        private PickupPlayerState Player => _players[0];

        /// <summary>Avance de <paramref name="seconds"/> et rend les événements de cette période.</summary>
        private List<PickupEvent> Run(float seconds)
        {
            _events.Clear();
            for (int i = 0; i < (int)(seconds / Step); i++)
            {
                _director.Tick(Step, _players, _geometry, _random, _events);
            }

            return _events.ToList();
        }

        private List<PickupEvent> Run(float seconds, PickupEventKind kind) => Run(seconds).Where(e => e.Kind == kind).ToList();

        [Fact]
        public void Medkit_appears_below_sixty_health_one_at_a_time()
        {
            Player.Health = 60;
            Assert.Empty(Run(10f));

            Player.Health = 59;
            PickupEvent medkit = Assert.Single(Run(Step));
            Assert.Equal((PickupEventKind.Spawned, PickupType.Medkit, Spot, -1), (medkit.Kind, medkit.Type, medkit.Position, medkit.PlayerIndex));
            Assert.Equal(medkit.PickupId, Assert.Single(_director.Active).PickupId);

            Assert.Empty(Run(100f));
        }

        [Fact]
        public void Forty_five_seconds_between_two_medkits()
        {
            Player.Health = 40;
            Run(Step);
            Player.Position = Spot;
            Assert.Equal(PickupEventKind.PickedUp, Assert.Single(Run(Step)).Kind);
            Player.Position = Vector3.Zero;

            // Première trousse à t = 0,5 s, ramassée à 1 s : rien avant 45,5 s.
            Assert.Empty(Run(44f));
            Assert.Equal(PickupEventKind.Spawned, Assert.Single(Run(Step)).Kind);
        }

        [Fact]
        public void Unclaimed_pickup_disappears_after_a_hundred_and_twenty_seconds()
        {
            Player.Health = 40;
            uint id = Assert.Single(Run(Step)).PickupId;

            Assert.Empty(Run(119.5f));
            List<PickupEvent> events = Run(Step);

            Assert.Equal((PickupEventKind.Despawned, id), (events[0].Kind, events[0].PickupId));
            Assert.Equal((PickupEventKind.Spawned, PickupType.Medkit), (events[1].Kind, events[1].Type));
            Assert.NotEqual(id, events[1].PickupId);
        }

        [Theory]
        [InlineData(3.4f, true, false)] // à 1,6 m
        [InlineData(3.5f, true, true)] // à 1,5 m
        [InlineData(5f, true, true)]
        [InlineData(5f, false, false)] // un joueur à terre ne ramasse rien
        public void Pickup_within_one_and_a_half_metres(float x, bool alive, bool taken)
        {
            Player.Health = 40;
            Run(Step);
            Player.Position = new Vector3(x, 1.4f, 0f);
            Player.IsAlive = alive;

            List<PickupEvent> picked = Run(Step, PickupEventKind.PickedUp);

            Assert.Equal(taken, picked.Count == 1);
            Assert.Equal(taken, _director.Active.Count == 0);
            Assert.True(!taken || (picked[0].PlayerIndex == 0 && picked[0].Type == PickupType.Medkit));
        }

        [Theory]
        [InlineData(WeaponId.AssaultRifle, 45, false)] // 25 % de 180
        [InlineData(WeaponId.AssaultRifle, 44, true)]
        [InlineData(WeaponId.SniperRifle, 8, false)] // 25 % de 30 = 7,5
        [InlineData(WeaponId.SniperRifle, 7, true)]
        public void Ammo_crate_appears_below_a_quarter_of_the_reserve(WeaponId weapon, int reserve, bool expected)
        {
            // Sans l'arme : pistolet seul, réserve illimitée, jamais de caisse.
            Player.SetReserve(weapon, reserve);
            Assert.Empty(Run(5f));

            Player.SetLoaned(weapon, true);
            List<PickupEvent> events = Run(200f, PickupEventKind.Spawned);

            // Une seule à la fois : après 120 s la première disparaît et une autre la remplace.
            Assert.Equal(expected ? 2 : 0, events.Count);
            Assert.All(events, e => Assert.Equal(PickupType.AmmoCrate, e.Type));
            Assert.Equal(expected ? 1 : 0, _director.Active.Count);
        }

        [Theory]
        [InlineData(WeaponId.AssaultRifle, 60)]
        [InlineData(WeaponId.SniperRifle, 10)]
        public void Weapon_crate_lends_its_weapon_with_ammo(WeaponId weapon, int ammo)
        {
            _director.BeginGroup(new[] { new EncounterPickup { PickupId = 7, Type = PickupType.WeaponCrate, Weapon = weapon } });

            PickupEvent crate = Assert.Single(Run(Step));
            Assert.Equal((PickupEventKind.Spawned, 1u, 7u, PickupType.WeaponCrate, Spot), (crate.Kind, crate.PickupId, crate.EncounterPickupId, crate.Type, crate.Position));

            Player.Position = Spot;
            PickupEvent taken = Assert.Single(Run(Step));
            Assert.Equal((PickupEventKind.PickedUp, 1u, 7u, 0, weapon, ammo), (taken.Kind, taken.PickupId, taken.EncounterPickupId, taken.PlayerIndex, taken.Weapon, taken.LoanAmmo));
        }

        [Fact]
        public void Nothing_spawns_without_a_valid_point_and_it_is_retried()
        {
            _geometry.SpawnPoints.Clear();
            _geometry.SpawnPoints.Add(new Vector3(60f, 0f, 0f));
            Player.Health = 40;
            _director.BeginGroup(new[] { new EncounterPickup { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = WeaponId.SniperRifle } });
            Assert.Empty(Run(10f));

            _director.BeginGroup(Array.Empty<EncounterPickup>());
            _geometry.SpawnPoints.Add(Spot);
            Assert.Equal(PickupType.Medkit, Assert.Single(Run(Step)).Type);
        }

        [Fact]
        public void Outdoors_objects_are_placed_around_the_player_who_needs_them()
        {
            _geometry.PlayableArea = 150f;
            _geometry.SpawnPoints.Clear();
            _geometry.SpawnPoints.AddRange(new[] { new Vector3(105f, 0f, 0f), new Vector3(120f, 0f, 0f), new Vector3(151f, 0f, 0f) });
            _players.Add(new PickupPlayerState { Health = 30, Position = new Vector3(100f, 1.4f, 0f) });

            PickupEvent medkit = Assert.Single(Run(Step));

            Assert.Equal(new Vector3(120f, 0f, 0f), medkit.Position);
            Assert.All(_geometry.Queries, query => Assert.Equal((_players[1].Position, 50f), (query.Around, query.MaxDistance)));
            Assert.InRange(_geometry.Queries[0].MinDistance, 15f, 50f);
        }

        private static EncounterPickup Crate(WeaponId weapon) => new EncounterPickup { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = weapon };

        [Fact]
        public void Every_pickup_gets_a_unique_increasing_id_across_groups()
        {
            // Chaque rencontre numérote sa caisse 1 ; la première n'est pas ramassée quand la seconde arrive.
            Player.Health = 40;
            var ids = new List<uint>();
            for (int group = 0; group < 3; group++)
            {
                _director.BeginGroup(new[] { Crate(group == 1 ? WeaponId.AssaultRifle : WeaponId.SniperRifle) });
                List<PickupEvent> spawned = Run(30f, PickupEventKind.Spawned);
                Assert.All(spawned.Where(e => e.Type == PickupType.WeaponCrate), e => Assert.Equal(1u, e.EncounterPickupId));
                Assert.All(spawned.Where(e => e.Type != PickupType.WeaponCrate), e => Assert.Equal(0u, e.EncounterPickupId));
                ids.AddRange(spawned.Select(e => e.PickupId));
            }

            // Une trousse et trois caisses, toutes présentes en même temps.
            Assert.Equal(new uint[] { 1, 2, 3, 4 }, ids);
            Assert.Equal(new uint[] { 1, 2, 3, 4 }, _director.Active.Select(p => p.PickupId).OrderBy(id => id));
            Assert.Equal(3, _director.Active.Count(p => p.Type == PickupType.WeaponCrate));
        }

        [Fact]
        public void When_two_players_reach_a_pickup_in_the_same_step_the_first_takes_it()
        {
            Player.Health = 40;
            _players.Add(new PickupPlayerState { Health = 20, Position = new Vector3(0f, 1.4f, 9f) });
            Run(Step);
            Player.Position = Spot;
            _players[1].Position = Spot;

            // Les deux sont encore blessés : une nouvelle trousse ne peut pas apparaître avant 45 s.
            PickupEvent taken = Assert.Single(Run(Step));
            Assert.Equal((PickupEventKind.PickedUp, 0), (taken.Kind, taken.PlayerIndex));
        }

        [Fact]
        public void A_medkit_is_left_for_a_player_who_needs_it()
        {
            Player.Health = 40;
            _players.Add(new PickupPlayerState { Health = 100, Position = Spot });

            // Le coéquipier, vie pleine, est sur la trousse : il ne la prend pas.
            Assert.Equal(PickupEventKind.Spawned, Assert.Single(Run(Step)).Kind);
            Assert.Empty(Run(5f));

            _players[1].Health = 99;
            Assert.Equal((PickupEventKind.PickedUp, 1), (Run(Step)[0].Kind, _events[0].PlayerIndex));
        }

        [Fact]
        public void An_ammo_crate_is_left_for_a_player_whose_reserve_is_not_full()
        {
            Player.UnlockedWeapons = new[] { WeaponId.Pistol, WeaponId.AssaultRifle };
            Player.SetReserve(WeaponId.AssaultRifle, 10);
            var mate = new PickupPlayerState { Health = 100, Position = Spot, UnlockedWeapons = new[] { WeaponId.Pistol, WeaponId.AssaultRifle } };
            mate.SetReserve(WeaponId.AssaultRifle, 180);
            _players.Add(mate);

            // Réserve pleine (180) ou pistolet seul : la caisse ne sert à rien, elle reste.
            Assert.Equal(PickupType.AmmoCrate, Assert.Single(Run(Step)).Type);
            Assert.Empty(Run(5f));

            mate.SetReserve(WeaponId.AssaultRifle, 179);
            PickupEvent taken = Run(Step, PickupEventKind.PickedUp).Single();
            Assert.Equal((PickupType.AmmoCrate, 1), (taken.Type, taken.PlayerIndex));
        }

        [Fact]
        public void Several_hurt_players_share_a_single_medkit_placed_near_the_first()
        {
            Player.Health = 30;
            _players.Add(new PickupPlayerState { Health = 10, Position = new Vector3(0f, 1.4f, 2f) });
            _players.Add(new PickupPlayerState { Health = 50, Position = new Vector3(0f, 1.4f, -2f) });

            PickupEvent medkit = Assert.Single(Run(40f));

            Assert.Equal(PickupType.Medkit, medkit.Type);
            Assert.All(_geometry.Queries, query => Assert.Equal(Player.Position, query.Around));
        }

        [Fact]
        public void Several_loaned_weapons_all_count_for_the_ammo_crate()
        {
            // Deux armes prêtées : le fusil d'assaut plein (180), le fusil de précision presque vide (5 sur 30).
            Player.SetReserve(WeaponId.AssaultRifle, 180);
            Player.SetReserve(WeaponId.SniperRifle, 5);
            Player.SetLoaned(WeaponId.AssaultRifle, true);
            Assert.Empty(Run(5f));

            Player.SetLoaned(WeaponId.SniperRifle, true);
            Assert.True(Player.IsLoaned(WeaponId.AssaultRifle) && Player.IsLoaned(WeaponId.SniperRifle));
            Assert.True(Player.Carries(WeaponId.AssaultRifle) && Player.Carries(WeaponId.SniperRifle));

            Assert.Equal(PickupType.AmmoCrate, Assert.Single(Run(Step)).Type);

            // Le prêt se rend arme par arme.
            Player.SetLoaned(WeaponId.SniperRifle, false);
            Assert.False(Player.Carries(WeaponId.SniperRifle));
            Assert.True(Player.Carries(WeaponId.AssaultRifle));
        }

        [Fact]
        public void At_30_steps_per_second_a_pickup_disappears_exactly_3600_steps_after_it_appeared()
        {
            // Annexe A : « Un objet non ramassé disparaît après 120 s. »
            Assert.Equal(120f, Config.Pickups.DespawnSeconds);
            Player.Health = 40;
            _director.Tick(1f / 30f, _players, _geometry, _random, _events);
            Assert.Equal(PickupEventKind.Spawned, Assert.Single(_events).Kind);
            _geometry.SpawnPoints.Clear();
            _events.Clear();

            for (int step = 1; step < 3600; step++)
            {
                _director.Tick(1f / 30f, _players, _geometry, _random, _events);
            }

            Assert.Empty(_events);
            _director.Tick(1f / 30f, _players, _geometry, _random, _events);
            Assert.Equal(PickupEventKind.Despawned, Assert.Single(_events).Kind);
        }

        [Fact]
        public void A_dead_player_triggers_nothing()
        {
            Player.Health = 0;
            Player.IsAlive = false;
            Player.SetLoaned(WeaponId.SniperRifle, true);
            _director.BeginGroup(new[] { Crate(WeaponId.AssaultRifle) });

            Assert.Empty(Run(10f));
            Assert.Empty(_geometry.Queries);

            // Un coéquipier debout et en bonne santé : seule la caisse de la rencontre apparaît, près de lui.
            _players.Add(new PickupPlayerState { Health = 100, Position = new Vector3(1f, 1.4f, 0f) });
            Assert.Equal(PickupType.WeaponCrate, Assert.Single(Run(10f)).Type);
            Assert.All(_geometry.Queries, query => Assert.Equal(_players[1].Position, query.Around));
        }

        [Fact]
        public void Retry_timers_are_per_pickup_type()
        {
            var director = new PickupDirector(Config, placementRetrySeconds: 10f);
            _geometry.SpawnPoints.Clear();
            Player.Health = 40;
            director.Tick(Step, _players, _geometry, _random, _events);

            // La trousse attend 10 s ; la caisse de munitions, demandée ensuite, n'attend pas.
            _geometry.SpawnPoints.Add(Spot);
            Player.SetLoaned(WeaponId.SniperRifle, true);
            director.Tick(Step, _players, _geometry, _random, _events);

            Assert.Equal(PickupType.AmmoCrate, Assert.Single(_events).Type);
        }

        [Fact]
        public void A_step_without_event_allocates_nothing()
        {
            // Un objet présent, un joueur blessé à qui il manque des munitions : tous les chemins tournent.
            Player.Health = 40;
            Player.SetLoaned(WeaponId.SniperRifle, true);
            Run(5f);
            _geometry.SpawnPoints.Clear();
            Assert.Equal(2, _director.Active.Count);
            _events.Clear();
            for (int i = 0; i < 20; i++)
            {
                _director.Tick(Step, _players, _geometry, _random, _events);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                _director.Tick(Step, _players, _geometry, _random, _events);
            }

            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Empty(_events);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new PickupDirector(null!));
            Assert.Throws<ArgumentNullException>(() => _director.BeginGroup(null!));
            Assert.Throws<ArgumentNullException>(() => _director.Tick(Step, null!, _geometry, _random, _events));
            Assert.Throws<ArgumentNullException>(() => _director.Tick(Step, _players, null!, _random, _events));
            Assert.Throws<ArgumentNullException>(() => _director.Tick(Step, _players, _geometry, null!, _events));
            Assert.Throws<ArgumentNullException>(() => _director.Tick(Step, _players, _geometry, _random, null!));
            Assert.Throws<ArgumentException>(() => _director.BeginGroup(new EncounterPickup[] { null! }));
        }
    }
}
