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

            Player.LoanedWeapon = weapon;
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
            Assert.Equal((PickupEventKind.Spawned, 7u, PickupType.WeaponCrate, Spot), (crate.Kind, crate.PickupId, crate.Type, crate.Position));

            Player.Position = Spot;
            PickupEvent taken = Assert.Single(Run(Step));
            Assert.Equal((PickupEventKind.PickedUp, 7u, 0, weapon, ammo), (taken.Kind, taken.PickupId, taken.PlayerIndex, taken.Weapon, taken.LoanAmmo));

            // Les identifiants locaux suivent ceux de la rencontre.
            Player.Position = Vector3.Zero;
            Player.Health = 10;
            Assert.Equal(8u, Assert.Single(Run(Step)).PickupId);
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
            SpawnQuery query = Assert.Single(_geometry.Queries);
            Assert.Equal((_players[1].Position, 15f, 50f), (query.Around, query.MinDistance, query.MaxDistance));
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new PickupDirector(null!));
            Assert.Throws<ArgumentNullException>(() => _director.BeginGroup(null!));
            Assert.Throws<ArgumentNullException>(() => _director.Tick(Step, null!, _geometry, _random, _events));
            Assert.Throws<ArgumentNullException>(() => _director.Tick(Step, _players, _geometry, _random, null!));
        }
    }
}
