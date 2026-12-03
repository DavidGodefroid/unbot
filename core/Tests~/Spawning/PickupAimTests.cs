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
    /// <summary>Niveau D (ADR 0016, point 7) : objets à la distance intérieure, ramassés en gardant le
    /// réticule dessus <c>pickup_aim_s</c>. Pas de 0,25 s, exact en flottant.</summary>
    public class PickupAimTests
    {
        private const float Step = 0.25f;

        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static readonly Vector3 Eye = new Vector3(0f, 1.4f, 0f);

        private static readonly Vector3 Spot = new Vector3(0f, 0f, 5f);

        private readonly PickupDirector _director = new PickupDirector(Config, 0f, aimPickupSeconds: 1f);
        private readonly TestGeometry _geometry = new TestGeometry();
        private readonly TestRandom _random = new TestRandom(3);
        private readonly List<PickupEvent> _events = new List<PickupEvent>();
        private readonly List<PickupPlayerState> _players = new List<PickupPlayerState>
        {
            new PickupPlayerState { Health = 40, Position = Eye, UnlockedWeapons = new[] { WeaponId.Pistol } },
        };

        public PickupAimTests()
        {
            _geometry.SpawnPoints.Add(Spot);
        }

        private PickupPlayerState Player => _players[0];

        private List<PickupEvent> Run(float seconds, PickupEventKind kind)
        {
            _events.Clear();
            for (int i = 0; i < (int)Math.Round(seconds / Step); i++)
            {
                _director.Tick(Step, _players, _geometry, _random, _events);
            }

            return _events.Where(e => e.Kind == kind).ToList();
        }

        private void Aim(Vector3 at) => Player.Aim = Vector3.Normalize(at - Player.Position);

        [Fact]
        public void The_aim_duration_must_be_positive_and_finite()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PickupDirector(Config, 0f, 0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PickupDirector(Config, 0f, float.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PickupDirector(Config, 0f, float.PositiveInfinity));
        }

        [Fact]
        public void Outside_tier_d_the_aim_progress_stays_zero()
        {
            var director = new PickupDirector(Config);
            Player.Position = Spot;
            Aim(Spot + Vector3.UnitZ);
            director.Tick(Step, _players, _geometry, _random, _events);
            director.Tick(Step, _players, _geometry, _random, _events);

            Assert.Equal(0f, director.AimProgress);
        }

        [Fact]
        public void Objects_are_placed_at_the_indoor_distance_even_on_a_large_area()
        {
            _geometry.PlayableArea = 1000f;

            Run(Step, PickupEventKind.Spawned);

            SpawnQuery query = Assert.Single(_geometry.Queries);
            Assert.Equal(Config.Pickups.IndoorDistanceMeters.Max, query.MaxDistance);
            Assert.InRange(query.MinDistance, Config.Pickups.IndoorDistanceMeters.Min, Config.Pickups.IndoorDistanceMeters.Max);
        }

        [Fact]
        public void Standing_on_the_object_does_not_pick_it_up()
        {
            Assert.Single(Run(Step, PickupEventKind.Spawned));
            Player.Position = new Vector3(Spot.X, Eye.Y, Spot.Z);
            Player.Aim = Vector3.UnitX;

            Assert.Empty(Run(10f, PickupEventKind.PickedUp));
        }

        [Fact]
        public void Keeping_the_reticle_on_the_object_for_the_aim_duration_picks_it_up()
        {
            PickupEvent medkit = Assert.Single(Run(Step, PickupEventKind.Spawned));
            Aim(Spot);

            Assert.Empty(Run(1f - Step, PickupEventKind.PickedUp));
            PickupEvent taken = Assert.Single(Run(Step, PickupEventKind.PickedUp));
            Assert.Equal((medkit.PickupId, 0), (taken.PickupId, taken.PlayerIndex));
            Assert.Empty(_director.Active);
        }

        [Fact]
        public void Looking_away_resets_the_aim_progress()
        {
            Assert.Single(Run(Step, PickupEventKind.Spawned));
            Aim(Spot);
            Run(1f - Step, PickupEventKind.PickedUp);

            Assert.Equal(0.75f, _director.AimProgress);
            Player.Aim = -Vector3.UnitZ;
            Assert.Empty(Run(Step, PickupEventKind.PickedUp));
            Assert.Equal(0f, _director.AimProgress);
            Aim(Spot);
            Assert.Empty(Run(1f - Step, PickupEventKind.PickedUp));
            Assert.Single(Run(Step, PickupEventKind.PickedUp));
        }

        [Theory]
        [InlineData(1.49f, true)]
        [InlineData(1.51f, false)]
        public void The_reticle_is_on_the_object_within_the_pickup_radius_of_it(float offset, bool taken)
        {
            Assert.Equal(1.5f, Config.Pickups.PickupRadiusMeters);
            Assert.Single(Run(Step, PickupEventKind.Spawned));
            Player.Position = new Vector3(offset, 0f, 0f);
            Player.Aim = Vector3.UnitZ;

            Assert.Equal(taken ? 1 : 0, Run(2f, PickupEventKind.PickedUp).Count);
        }

        [Fact]
        public void An_object_behind_the_player_is_not_aimed_at()
        {
            Assert.Single(Run(Step, PickupEventKind.Spawned));
            Player.Position = Spot + new Vector3(0f, 0f, 1f);
            Player.Aim = Vector3.UnitZ;

            Assert.Empty(Run(2f, PickupEventKind.PickedUp));
        }

        [Fact]
        public void Only_a_useful_object_is_picked_up_and_a_dead_player_picks_up_nothing()
        {
            Assert.Single(Run(Step, PickupEventKind.Spawned));
            Aim(Spot);
            Player.Health = 100;
            Assert.Empty(Run(2f, PickupEventKind.PickedUp));

            Player.Health = 40;
            Player.IsAlive = false;
            Assert.Empty(Run(2f, PickupEventKind.PickedUp));

            Player.IsAlive = true;
            Assert.Single(Run(1f, PickupEventKind.PickedUp));
        }
    }
}
