using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Core.Tests.Player;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Niveau D, appareils sans ARCore (ADR 0016, points 5 à 8) ; les niveaux A, B, C ne changent pas.</summary>
    public class TierDTests
    {
        internal static readonly TierDConfig TierD = BalanceLoader.LoadTierDFromDirectory(BalanceSpecTests.BalanceDirectory);

        internal static readonly BalanceConfig ConfigD = SimWorld.Config.WithTierD(TierD);

        /// <summary>Réglages du niveau D avec un texte de <c>tier_d.json</c> remplacé.</summary>
        internal static TierDConfig TierDWith(string oldText, string newText)
        {
            string text = File.ReadAllText(Path.Combine(BalanceSpecTests.BalanceDirectory, BalanceLoader.TierDFile));
            Assert.Contains(oldText, text, StringComparison.Ordinal);
            return BalanceLoader.LoadTierD(_ => text.Replace(oldText, newText, StringComparison.Ordinal));
        }

        internal static SimWorld World(DeviceTier tier, FakeWorldGeometry geometry, BalanceConfig? config = null, FakeBackendMode mode = FakeBackendMode.Online)
        {
            return new SimWorld(geometry, mode: mode, options: new GameSimulationOptions { DeviceTier = tier }, config: config ?? ConfigD);
        }

        [Fact]
        public void Tier_d_requires_the_tier_d_settings()
        {
            ArgumentException e = Assert.Throws<ArgumentException>(() => World(DeviceTier.D, SimWorld.OpenRoom(), SimWorld.Config));

            Assert.Contains("tier_d.json", e.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(DeviceTier.A, 0f)]
        [InlineData(DeviceTier.B, 0f)]
        [InlineData(DeviceTier.C, 0f)]
        [InlineData(DeviceTier.D, 60f)]
        public void Tier_d_declares_its_playable_area_instead_of_the_geometry_one(DeviceTier tier, float tierDArea)
        {
            SimWorld world = World(tier, SimWorld.OpenRoom());
            world.StartFirstGroup();

            // 0 dans les données : la surface de la géométrie, inchangée aux niveaux A, B, C.
            float area = tier == DeviceTier.D ? tierDArea : world.Geometry.PlayableArea;
            Assert.NotEqual(TierD.PlayableAreaSquareMeters, world.Geometry.PlayableArea);
            EncounterRequest request = world.Backend.Requests[0];
            Assert.Equal(area, request.PlayableAreaM2, 3);
            Assert.Equal(tier, request.DeviceTier);
            Assert.Equal(area, world.Sim.PlayableArea, 3);
        }

        [Theory]
        [InlineData(DeviceTier.A, 6, 12)]
        [InlineData(DeviceTier.D, 4, 6)]
        public void Offline_the_local_group_is_sized_by_the_declared_area(DeviceTier tier, int min, int max)
        {
            SimWorld world = World(tier, FakeWorldGeometry.OpenField(), mode: FakeBackendMode.Offline);
            world.StartFirstGroup();

            Assert.InRange(world.Of(GameEventKind.GroupStarted).Last().Amount, min, max);
        }

        [Theory]
        [InlineData(DeviceTier.A, 30)]
        [InlineData(DeviceTier.C, 30)]
        [InlineData(DeviceTier.D, 60)]
        public void Robot_damage_is_multiplied_at_tier_d_only(DeviceTier tier, int damage)
        {
            BalanceConfig config = SimWorld.Config.WithTierD(TierDWith("\"robot_damage_multiplier\": 1.0", "\"robot_damage_multiplier\": 2.0"));
            SimWorld world = World(tier, SimWorld.OpenRoom(), config);
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDamaged) == 1, 30));
            GameEvent hit = world.Of(GameEventKind.PlayerDamaged)[0];
            Assert.Equal(damage, hit.Amount);
            Assert.Equal(100 - damage, world.Sim.Health);
            Assert.Equal(damage, world.Of(GameEventKind.RobotShot).Last(e => e.Flag).Amount);
        }

        [Fact]
        public void A_fractional_multiplier_rounds_like_the_damage_to_robots()
        {
            BalanceConfig config = SimWorld.Config.WithTierD(TierDWith("\"robot_damage_multiplier\": 1.0", "\"robot_damage_multiplier\": 0.25"));
            SimWorld world = World(DeviceTier.D, SimWorld.OpenRoom(), config);
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDamaged) == 1, 30));
            Assert.Equal(GameSimulation.RoundDamage(30 * 0.25f), world.Of(GameEventKind.PlayerDamaged)[0].Amount);
        }

        [Theory]
        [InlineData(DeviceTier.A, false)]
        [InlineData(DeviceTier.B, false)]
        [InlineData(DeviceTier.D, true)]
        public void At_tier_d_health_regenerates_out_of_cover_with_the_same_delay_rate_and_cap(DeviceTier tier, bool regenerates)
        {
            // Délai réduit à 0,5 s pour que la vie remonte entre deux tirs de la Brute, en pleine vue.
            BalanceConfig player = PlayerHealthTests.ConfigWith(BalanceLoader.PlayerFile, "\"delay_s\": 4.0", "\"delay_s\": 0.5");
            SimWorld world = World(tier, SimWorld.OpenRoom(), player.WithTierD(TierD));
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Sim.Health <= 40, 60));
            uint lastHit = world.Of(GameEventKind.PlayerDamaged).Last().Step;

            // Rien avant le délai, pas même au niveau D.
            world.Step(SimWorld.Steps(0.5) - 1);
            Assert.Equal(40f, world.Sim.HealthExact);
            Assert.False(world.Sim.InCover);

            world.Step(SimWorld.Steps(1));
            Assert.False(world.Sim.InCover);
            Assert.Equal(lastHit, world.Of(GameEventKind.PlayerDamaged).Last().Step);
            Assert.Equal(regenerates ? 45f : 40f, world.Sim.HealthExact, 2);
        }

        [Fact]
        public void At_tier_d_regeneration_stops_at_the_cap()
        {
            BalanceConfig player = PlayerHealthTests.ConfigWith(BalanceLoader.PlayerFile, "\"delay_s\": 4.0", "\"delay_s\": 0.5");
            SimWorld world = World(DeviceTier.D, SimWorld.OpenRoom(), player.WithTierD(TierD));
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Sim.Health <= 40, 60));

            // Le joueur détruit la Brute : la vie remonte jusqu'au plafond (50), pas au-delà.
            Assert.True(world.Kill(1));
            world.Step(SimWorld.Steps(10));
            Assert.Equal(SimWorld.Config.Player.RegenCap, world.Sim.Health);
        }

        [Fact]
        public void At_tier_d_walking_onto_a_crate_does_nothing_but_aiming_at_it_picks_it_up()
        {
            SimWorld world = World(DeviceTier.D, SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout }, WeaponId.AssaultRifle);
            world.StartFirstGroup();
            world.Step();
            GameEvent crate = Assert.Single(world.Of(GameEventKind.PickupSpawned));
            float distance = Vector2.Distance(new Vector2(crate.Position.X, crate.Position.Z), new Vector2(0.1f, 0.1f));
            Assert.InRange(distance, 3f, 8f);

            // Debout sur la caisse, regard au loin : rien.
            Vector3 start = world.Pose.Position;
            world.Teleport(crate.Position.X, crate.Position.Z);
            world.Pose.Rotation = Quaternion.Identity;
            world.Step(SimWorld.Steps(2));
            Assert.False(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Equal(0f, world.Sim.PickupAimProgress);

            // Réticule sur la caisse pendant pickup_aim_s : prise au dernier pas, pas avant.
            world.Teleport(start.X, start.Z, start.Y);
            int steps = SimWorld.Steps(TierD.PickupAimSeconds);
            for (int i = 0; i < steps; i++)
            {
                world.Pose.LookAt(crate.Position);
                Assert.False(world.Sim.HasWeapon(WeaponId.AssaultRifle));
                world.Step();
                if (i == (steps / 2) - 1)
                {
                    Assert.Equal(0.5f, world.Sim.PickupAimProgress, 3);
                }
            }

            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Equal(1, world.Count(GameEventKind.PickupCollected));
        }

        [Fact]
        public void At_tier_a_the_crate_is_still_picked_up_by_walking_and_aiming_does_nothing()
        {
            SimWorld world = World(DeviceTier.A, SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout }, WeaponId.AssaultRifle);
            world.StartFirstGroup();
            world.Step();
            GameEvent crate = Assert.Single(world.Of(GameEventKind.PickupSpawned));

            world.Pose.LookAt(crate.Position);
            world.Step(SimWorld.Steps(2));
            Assert.False(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Equal(0f, world.Sim.PickupAimProgress);

            world.Teleport(crate.Position.X, crate.Position.Z);
            world.Step();
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
        }
    }
}
