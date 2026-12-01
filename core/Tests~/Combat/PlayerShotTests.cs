using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;
using static Game.Core.Tests.Combat.CombatTestData;

namespace Game.Core.Tests.Combat
{
    /// <summary>Tir complet en un appel : arsenal, dispersion, résolution contre le salon de test.</summary>
    public class PlayerShotTests
    {
        private static readonly WeaponInput Tapped = new WeaponInput(triggerHeld: true, triggerPressed: true);

        private static readonly RobotConfig Soldier = Config.Robots[RobotType.Soldier];

        // Salon : joueur en (0, 1,6, -2) ; un Soldat caché derrière la bibliothèque, un autre à découvert.
        private static readonly ShotTarget[] Robots =
        {
            ShotTarget.FromRobot(1, new Vector3(-2f, 0f, 2f), Soldier, true),
            ShotTarget.FromRobot(2, new Vector3(1.5f, 0f, 0.5f), Soldier, true),
        };

        [Fact]
        public void A_robot_in_the_open_is_hit_with_the_spread_of_the_weapon()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            Pose camera = LookingAt(room, new Vector3(1.5f, 1f, 0.5f));
            var arsenal = new PlayerArsenal(Config.Weapons, 1);

            bool fired = PlayerShot.Step(arsenal, TickSeconds, Tapped, camera, new TestRandom(11), room, Robots, out FiredShot shot);

            Assert.True(fired);
            Assert.Equal(WeaponId.Pistol, shot.Weapon);
            Assert.Equal(new Vector3(0f, 1.6f, -2f), shot.Origin);
            Assert.Equal(1f, shot.Direction.Length(), 4);
            Assert.InRange(SpreadConeTests.AngleDegrees(camera.Forward, shot.Direction), 0f, 1.01f); // pistolet : 1°
            Assert.Equal(ShotHitKind.Robot, shot.Result.Kind);
            Assert.Equal(2u, shot.Result.RobotId);
            Assert.Equal(20f, shot.Result.Damage);
            Assert.Equal(11, arsenal.Magazine(WeaponId.Pistol));
        }

        [Fact]
        public void The_bookshelf_blocks_every_shot_at_the_hidden_robot()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            Pose camera = LookingAt(room, new Vector3(-2f, 1f, 2f));
            var arsenal = new PlayerArsenal(Config.Weapons, 1);
            var random = new TestRandom(5);
            int shots = 0;

            for (int tick = 0; tick < 100; tick++)
            {
                if (PlayerShot.Step(arsenal, TickSeconds, Tapped, camera, random, room, Robots, out FiredShot shot))
                {
                    shots++;
                    Assert.Equal(ShotHitKind.World, shot.Result.Kind);
                    Assert.Equal(0.8f, shot.Result.Point.Z, 3); // face de la bibliothèque côté joueur
                }
            }

            Assert.Equal(10, shots); // 3 tirs/s pendant 3,33 s : pas 0, 10, … 90
        }

        [Fact]
        public void No_shot_means_no_result_and_no_random_draw()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            Pose camera = LookingAt(room, new Vector3(1.5f, 1f, 0.5f));
            var arsenal = new PlayerArsenal(Config.Weapons, 1);
            var random = new TestRandom(3);
            var reference = new TestRandom(3);

            Assert.False(PlayerShot.Step(arsenal, TickSeconds, default, camera, random, room, Robots, out FiredShot idle));
            Assert.Equal(ShotHitKind.None, idle.Result.Kind);
            Assert.Equal(reference.NextUInt(), random.NextUInt());

            // Un tir consomme exactement deux valeurs.
            Assert.True(PlayerShot.Step(arsenal, TickSeconds, Tapped, camera, random, room, Robots, out _));
            reference.NextFloat();
            reference.NextFloat();
            Assert.Equal(reference.NextUInt(), random.NextUInt());
        }

        [Theory]
        [InlineData(150f, true)]
        [InlineData(199f, true)]
        [InlineData(201f, false)]
        public void The_ray_stops_at_the_maximum_shot_distance(float distance, bool expectedHit)
        {
            // ADR 0002 : portée maximale du rayon de 200 m. Fusil de précision en zoom (0,1°) :
            // 80 m de portée utile, donc 50 % des 120 points de dégâts au-delà de 160 m.
            Assert.Equal(200f, Config.Weapons.MaxShotDistanceMeters);
            var street = new FakeWorldGeometry(-5f, -5f, 5f, 5f);
            var camera = new Pose(new Vector3(0f, 1f, 0f), Quaternion.Identity);
            ShotTarget[] target = { ShotTarget.FromRobot(4, new Vector3(0f, 0f, distance + 0.35f), Soldier, true) };
            PlayerArsenal arsenal = Equipped(Config.Weapons, WeaponId.SniperRifle);
            var input = new WeaponInput(triggerPressed: true, zoom: true);

            Assert.True(PlayerShot.Step(arsenal, TickSeconds, input, camera, new TestRandom(9), street, target, out FiredShot shot));

            Assert.Equal(WeaponId.SniperRifle, shot.Weapon);
            Assert.Equal(expectedHit ? ShotHitKind.Robot : ShotHitKind.None, shot.Result.Kind);
            Assert.Equal(expectedHit ? (distance < 160f ? 67.5f : 60f) : 0f, shot.Result.Damage, 0);
        }

        [Fact]
        public void A_missing_arsenal_is_rejected()
        {
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();

            Assert.Throws<ArgumentNullException>(() => PlayerShot.Step(
                null!, TickSeconds, Tapped, new Pose(Vector3.Zero, Quaternion.Identity), new TestRandom(1), room, Robots, out _));
        }

        private static Pose LookingAt(FakeWorldGeometry room, Vector3 target)
        {
            var pose = new FakePlayerPose(room.PlayerPosition);
            pose.LookAt(target);
            return new Pose(pose.Position, pose.Rotation);
        }
    }
}
