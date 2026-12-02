using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Section 2 (« Vie, soin, mort »), section 7 (sol détecté, 50 m au plus), ADR 0001 point 11.</summary>
    public class PickupPlacementTests
    {
        private static readonly PickupsConfig Pickups = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).Pickups;

        private static readonly Vector3 Player = new Vector3(10f, 1.4f, -4f);

        private readonly TestGeometry _geometry = new TestGeometry();
        private readonly List<Vector3> _scratch = new List<Vector3>();

        private static Vector3 AtDistance(float distance) => new Vector3(Player.X + distance, 0f, Player.Z);

        private bool TryFind(out Vector3 point, uint seed = 1)
        {
            return PickupPlacement.TryFindPoint(Pickups, Player, _geometry, new TestRandom(seed), _scratch, out point);
        }

        [Theory]
        [InlineData(30f, 3f, 8f)]
        [InlineData(100f, 3f, 8f)] // 100 m² n'est pas « strictement supérieur » : intérieur
        [InlineData(100.1f, 15f, 50f)]
        [InlineData(2000f, 15f, 50f)]
        public void Query_distances_follow_indoor_and_outdoor_rules(float area, float min, float max)
        {
            _geometry.PlayableArea = area;

            Assert.False(TryFind(out _));

            // Première recherche à partir d'une distance tirée dans l'intervalle, puis repli sur le minimum.
            Assert.Equal(2, _geometry.Queries.Count);
            Assert.InRange(_geometry.Queries[0].MinDistance, min, max);
            Assert.Equal(min, _geometry.Queries[1].MinDistance);
            Assert.All(_geometry.Queries, query => Assert.Equal((Player, max, false, 8), (query.Around, query.MaxDistance, query.PreferOutOfSight, query.MaxResults)));
            Assert.Equal(area > 100f, PickupPlacement.IsOutdoor(Pickups, area));
        }

        [Theory]
        [InlineData(30f, 2.9f, false)]
        [InlineData(30f, 3f, true)]
        [InlineData(30f, 8f, true)]
        [InlineData(30f, 8.1f, false)]
        [InlineData(150f, 14.9f, false)]
        [InlineData(150f, 15f, true)]
        [InlineData(150f, 50f, true)]
        [InlineData(150f, 50.1f, false)] // jamais au-delà de 50 m
        public void A_point_outside_the_distance_range_is_refused(float area, float distance, bool accepted)
        {
            _geometry.PlayableArea = area;
            _geometry.SpawnPoints.Add(AtDistance(distance));

            Assert.Equal(accepted, TryFind(out Vector3 point));
            Assert.Equal(accepted ? AtDistance(distance) : default, point);
        }

        [Fact]
        public void A_point_off_the_detected_floor_is_refused()
        {
            _geometry.SpawnPoints.AddRange(new[] { AtDistance(4f), AtDistance(5f) });
            _geometry.Walkable = p => p != AtDistance(4f);

            for (uint seed = 0; seed < 50; seed++)
            {
                Assert.True(TryFind(out Vector3 point, seed));
                Assert.Equal(AtDistance(5f), point);
            }

            _geometry.Walkable = p => false;
            Assert.False(TryFind(out _));
        }

        [Fact]
        public void The_point_is_drawn_among_the_valid_ones()
        {
            _geometry.SpawnPoints.AddRange(new[] { AtDistance(1f), AtDistance(4f), AtDistance(20f), AtDistance(6f) });
            var seen = new HashSet<Vector3>();
            for (uint seed = 0; seed < 100; seed++)
            {
                Assert.True(TryFind(out Vector3 point, seed));
                seen.Add(point);
            }

            Assert.Equal(2, seen.Count);
            Assert.Contains(AtDistance(4f), seen);
            Assert.Contains(AtDistance(6f), seen);
        }

        [Fact]
        public void Player_state_tracks_carried_weapons_and_reserves()
        {
            var state = new PickupPlayerState { UnlockedWeapons = new[] { WeaponId.Pistol, WeaponId.AssaultRifle } };
            state.SetReserve(WeaponId.AssaultRifle, 44);

            Assert.True(state.IsAlive);
            Assert.Equal(44, state.GetReserve(WeaponId.AssaultRifle));
            Assert.Equal(0, state.GetReserve(WeaponId.SniperRifle));
            Assert.True(state.Carries(WeaponId.AssaultRifle));
            Assert.False(state.Carries(WeaponId.SniperRifle));

            state.SetLoaned(WeaponId.SniperRifle, true);
            Assert.True(state.Carries(WeaponId.SniperRifle));
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            var random = new TestRandom(1);
            Assert.Throws<ArgumentNullException>(() => PickupPlacement.IsOutdoor(null!, 10f));
            Assert.Throws<ArgumentNullException>(() => PickupPlacement.TryFindPoint(null!, Player, _geometry, random, _scratch, out _));
            Assert.Throws<ArgumentNullException>(() => PickupPlacement.TryFindPoint(Pickups, Player, null!, random, _scratch, out _));
            Assert.Throws<ArgumentNullException>(() => PickupPlacement.TryFindPoint(Pickups, Player, _geometry, null!, _scratch, out _));
            Assert.Throws<ArgumentNullException>(() => PickupPlacement.TryFindPoint(Pickups, Player, _geometry, random, null!, out _));
        }
    }
}
