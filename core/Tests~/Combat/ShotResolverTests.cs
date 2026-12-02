using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Combat
{
    /// <summary>Section 2, « Visée et tir » : premier obstacle entre robots et géométrie réelle.</summary>
    public class ShotResolverTests
    {
        private const float MaxDistance = 500f;

        private static readonly BalanceConfig Config = CombatTestData.Config;

        // Caméra à 1 m du sol, visée horizontale vers +Z : traverse le corps d'un Soldat, sous son point faible.
        private static readonly Vector3 Eye = new Vector3(0f, 1f, 0f);

        [Fact]
        public void Nothing_on_the_ray_gives_no_hit()
        {
            ShotResult result = Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol);

            Assert.Equal(ShotHitKind.None, result.Kind);
            Assert.Equal(0f, result.Damage);
        }

        [Fact]
        public void Real_geometry_alone_gives_the_impact_point()
        {
            // Direction non normalisée : le résultat reste en mètres.
            ShotResult result = Fire(Wall(10f), Eye, new Vector3(0f, 0f, 4f), WeaponId.Pistol);

            Assert.Equal(ShotHitKind.World, result.Kind);
            Assert.Equal(new Vector3(0f, 1f, 10f), result.Point);
            Assert.Equal(10f, result.Distance, 4);
            Assert.Equal(0f, result.Damage);
        }

        [Fact]
        public void A_robot_in_front_of_a_wall_is_hit()
        {
            // Soldat : rayon de corps 0,35 m, donc entrée du rayon à 5 - 0,35 = 4,65 m.
            ShotResult result = Fire(Wall(10f), Eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(7, 5f));

            Assert.Equal(ShotHitKind.Robot, result.Kind);
            Assert.Equal(7u, result.RobotId);
            Assert.False(result.WeakPoint);
            Assert.Equal(4.65f, result.Distance, 4);
            Assert.Equal(4.65f, result.Point.Z, 4);
            Assert.Equal(20f, result.Damage);
        }

        [Fact]
        public void A_real_wall_between_player_and_robot_blocks_the_shot()
        {
            ShotResult result = Fire(Wall(3f), Eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(7, 5f));

            Assert.Equal(ShotHitKind.World, result.Kind);
            Assert.Equal(3f, result.Distance, 4);
            Assert.Equal(0f, result.Damage);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void The_nearest_of_two_aligned_robots_is_hit(bool nearestFirst)
        {
            ShotTarget near = Soldier(1, 5f);
            ShotTarget far = Soldier(2, 8f);
            ShotTarget[] targets = nearestFirst ? new[] { near, far } : new[] { far, near };

            ShotResult result = Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, targets);

            Assert.Equal(1u, result.RobotId);
            Assert.Equal(4.65f, result.Distance, 4);
        }

        [Fact]
        public void A_destroyed_or_invulnerable_robot_is_ignored()
        {
            ShotResult through = Fire(
                Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(1, 5f, targetable: false), Soldier(2, 8f));
            ShotResult none = Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(1, 5f, targetable: false));

            Assert.Equal(2u, through.RobotId);
            Assert.Equal(ShotHitKind.None, none.Kind);
        }

        [Fact]
        public void Weak_point_doubles_the_damage()
        {
            // Point faible du Soldat : sphère de 0,12 m à 1,55 m de haut.
            var eye = new Vector3(0f, 1.55f, 0f);
            ShotResult weak = Fire(Open(), eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(1, 5f));
            ShotResult body = Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(1, 5f));

            Assert.True(weak.WeakPoint);
            Assert.Equal(40f, weak.Damage);
            Assert.False(body.WeakPoint);
            Assert.Equal(20f, body.Damage);
        }

        [Theory]
        [InlineData(WeaponId.Pistol, 15f, 20f)]
        [InlineData(WeaponId.Pistol, 22.5f, 15f)]
        [InlineData(WeaponId.Pistol, 30f, 10f)]
        [InlineData(WeaponId.Pistol, 45f, 10f)]
        [InlineData(WeaponId.AssaultRifle, 30f, 14f)]
        [InlineData(WeaponId.AssaultRifle, 45f, 10.5f)]
        [InlineData(WeaponId.AssaultRifle, 60f, 7f)]
        [InlineData(WeaponId.AssaultRifle, 90f, 7f)]
        [InlineData(WeaponId.SniperRifle, 80f, 120f)]
        [InlineData(WeaponId.SniperRifle, 120f, 90f)]
        [InlineData(WeaponId.SniperRifle, 160f, 60f)]
        [InlineData(WeaponId.SniperRifle, 240f, 60f)]
        public void Damage_depends_on_the_distance_to_the_robot(WeaponId weapon, float distance, float expectedDamage)
        {
            // Le robot est placé pour que le rayon entre dans son corps exactement à « distance ».
            ShotTarget target = Soldier(1, distance + 0.35f);
            ShotResult body = Fire(Open(), Eye, Vector3.UnitZ, weapon, target);
            ShotResult weak = Fire(Open(), new Vector3(0f, 1.55f, 0f), Vector3.UnitZ, weapon, target);

            Assert.Equal(distance, body.Distance, 2);
            Assert.Equal(expectedDamage, body.Damage, 2);
            Assert.True(weak.WeakPoint);
            Assert.Equal(expectedDamage * 2f, weak.Damage, 2);
        }

        [Fact]
        public void Nothing_is_hit_beyond_the_ray_length()
        {
            ShotResult result = ShotResolver.Resolve(
                Wall(30f), Eye, Vector3.UnitZ, 20f, new[] { Soldier(1, 25f) }, Config.Weapons, Config.Weapons[WeaponId.Pistol]);

            Assert.Equal(ShotHitKind.None, result.Kind);
        }

        [Fact]
        public void Robots_beside_or_behind_the_ray_are_missed()
        {
            ShotTarget beside = ShotTarget.FromRobot(1, new Vector3(0.5f, 0f, 5f), Config.Robots[RobotType.Soldier], true);
            ShotTarget behind = Soldier(2, -5f);

            Assert.Equal(ShotHitKind.None, Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, beside, behind).Kind);
        }

        [Fact]
        public void A_flying_robot_is_a_cylinder_centred_on_its_position()
        {
            // Éclaireur en (0 ; 2 ; 6), position = centre du corps : cylindre de 0,3 m de rayon entre
            // 1,8 et 2,2 m de haut, point faible de 0,1 m de rayon à 0,2 m de la base, donc au centre.
            ShotTarget scout = ShotTarget.FromRobot(3, new Vector3(0f, 2f, 6f), Config.Robots[RobotType.Scout], true);
            Assert.Equal(1.8f, scout.Position.Y, 5);
            Assert.Equal(2f, scout.WeakPointCenter.Y, 5);

            ShotResult over = Fire(Open(), new Vector3(0f, 2.25f, 0f), Vector3.UnitZ, WeaponId.Pistol, scout);
            ShotResult top = Fire(Open(), new Vector3(0f, 2.15f, 0f), Vector3.UnitZ, WeaponId.Pistol, scout);
            ShotResult centre = Fire(Open(), new Vector3(0f, 2f, 0f), Vector3.UnitZ, WeaponId.Pistol, scout);
            ShotResult bottom = Fire(Open(), new Vector3(0f, 1.85f, 0f), Vector3.UnitZ, WeaponId.Pistol, scout);
            ShotResult under = Fire(Open(), new Vector3(0f, 1.75f, 0f), Vector3.UnitZ, WeaponId.Pistol, scout);

            // Juste au-dessus et juste au-dessous du corps : rien. Au centre : le point faible, dégâts doublés.
            Assert.Equal(ShotHitKind.None, over.Kind);
            Assert.Equal(ShotHitKind.None, under.Kind);
            Assert.True(centre.WeakPoint);
            Assert.Equal(5.7f, centre.Distance, 4);
            Assert.Equal(40f, centre.Damage);
            Assert.Equal(ShotHitKind.Robot, top.Kind);
            Assert.False(top.WeakPoint);
            Assert.Equal(20f, top.Damage);
            Assert.Equal(ShotHitKind.Robot, bottom.Kind);
            Assert.False(bottom.WeakPoint);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            WeaponConfig pistol = Config.Weapons[WeaponId.Pistol];

            Assert.Throws<ArgumentNullException>(() => ShotResolver.Resolve(
                null!, Eye, Vector3.UnitZ, MaxDistance, Array.Empty<ShotTarget>(), Config.Weapons, pistol));
            Assert.Throws<ArgumentNullException>(() => ShotResolver.Resolve(
                Open(), Eye, Vector3.UnitZ, MaxDistance, null!, Config.Weapons, pistol));
        }

        [Fact]
        public void Weak_point_counts_when_the_limit_falls_between_the_body_surface_and_the_sphere()
        {
            // Soldat à 5 m visé à 1,55 m : corps atteint à 4,65 m, sphère du point faible à 4,88 m.
            // Rayon limité à 4,7 m : le corps est touché, donc le point faible enfoui derrière aussi.
            var eye = new Vector3(0f, 1.55f, 0f);
            WeaponConfig pistol = Config.Weapons[WeaponId.Pistol];
            ShotResult result = ShotResolver.Resolve(
                Open(), eye, Vector3.UnitZ, 4.7f, new[] { Soldier(1, 5f) }, Config.Weapons, pistol);

            Assert.Equal(ShotHitKind.Robot, result.Kind);
            Assert.True(result.WeakPoint);
            Assert.Equal(4.65f, result.Distance, 4);
            Assert.Equal(40f, result.Damage);

            // Même chose avec un vrai mur à 4,7 m ; et limite avant le corps : rien n'est touché.
            Assert.True(Fire(Wall(4.7f), eye, Vector3.UnitZ, WeaponId.Pistol, Soldier(1, 5f)).WeakPoint);
            ShotResult shortRay = ShotResolver.Resolve(
                Open(), eye, Vector3.UnitZ, 4.6f, new[] { Soldier(1, 5f) }, Config.Weapons, pistol);
            Assert.Equal(ShotHitKind.None, shortRay.Kind);
        }

        [Theory]
        [InlineData(0f, 1.55f, 10f, 0f, 0f, -1f)] // de dos
        [InlineData(5f, 1.55f, 5f, -1f, 0f, 0f)] // de côté
        [InlineData(0f, 6f, 5f, 0f, -1f, 0f)] // du dessus
        [InlineData(-3f, 4.55f, 2f, 1f, -1f, 1f)] // en biais, de haut
        public void Weak_point_is_hit_from_any_side(float ox, float oy, float oz, float dx, float dy, float dz)
        {
            // Point faible du Soldat en (0, 1,55, 5), enfoui dans le corps.
            ShotResult result = Fire(
                Open(), new Vector3(ox, oy, oz), new Vector3(dx, dy, dz), WeaponId.Pistol, Soldier(1, 5f));

            Assert.Equal(ShotHitKind.Robot, result.Kind);
            Assert.True(result.WeakPoint);
            Assert.Equal(40f, result.Damage);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void At_equal_distance_the_first_robot_of_the_list_is_hit(bool swap)
        {
            // Deux Soldats symétriques de part et d'autre du rayon : même distance d'entrée.
            RobotConfig soldier = Config.Robots[RobotType.Soldier];
            ShotTarget left = ShotTarget.FromRobot(1, new Vector3(-0.2f, 0f, 5f), soldier, true);
            ShotTarget right = ShotTarget.FromRobot(2, new Vector3(0.2f, 0f, 5f), soldier, true);

            ShotResult result = swap
                ? Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, right, left)
                : Fire(Open(), Eye, Vector3.UnitZ, WeaponId.Pistol, left, right);

            Assert.Equal(swap ? 2u : 1u, result.RobotId);
        }

        [Theory]
        [InlineData(0f, 0f, 0f, 500f)] // direction nulle
        [InlineData(float.NaN, 0f, 1f, 500f)]
        [InlineData(0f, float.PositiveInfinity, 1f, 500f)]
        [InlineData(float.MaxValue, float.MaxValue, 0f, 500f)] // norme qui déborde
        [InlineData(0f, 0f, 1f, 0f)]
        [InlineData(0f, 0f, 1f, -1f)]
        [InlineData(0f, 0f, 1f, float.NaN)]
        [InlineData(0f, 0f, 1f, float.PositiveInfinity)]
        public void A_degenerate_ray_hits_nothing_and_never_reaches_the_geometry(float dx, float dy, float dz, float maxDistance)
        {
            var geometry = new CountingGeometry();
            ShotTarget[] targets = { Soldier(1, 5f) };
            WeaponConfig pistol = Config.Weapons[WeaponId.Pistol];

            ShotResult result = ShotResolver.Resolve(
                geometry, Eye, new Vector3(dx, dy, dz), maxDistance, targets, Config.Weapons, pistol);
            ShotResult badOrigin = ShotResolver.Resolve(
                geometry, new Vector3(float.NaN, 1f, 0f), Vector3.UnitZ, MaxDistance, targets, Config.Weapons, pistol);

            Assert.Equal(ShotHitKind.None, result.Kind);
            Assert.Equal(ShotHitKind.None, badOrigin.Kind);
            Assert.Equal(0, geometry.Raycasts);

            // Témoin : un rayon valide interroge bien cette géométrie, une fois.
            ShotResolver.Resolve(geometry, Eye, Vector3.UnitZ, MaxDistance, targets, Config.Weapons, pistol);
            Assert.Equal(1, geometry.Raycasts);
        }

        [Fact]
        public void Living_room_bookshelf_blocks_the_shot_and_a_robot_in_the_open_is_hit()
        {
            // Salon de FakeWorldGeometry : joueur debout en (0, 1,6, -2), bibliothèque de 2 m de haut
            // sur x de -2,4 à -1,2 et z de 0,8 à 1,2.
            FakeWorldGeometry room = FakeWorldGeometry.LivingRoom();
            RobotConfig soldier = Config.Robots[RobotType.Soldier];
            ShotTarget hidden = ShotTarget.FromRobot(1, new Vector3(-2f, 0f, 2f), soldier, true);
            ShotTarget exposed = ShotTarget.FromRobot(2, new Vector3(1.5f, 0f, 0.5f), soldier, true);
            Vector3 eye = room.PlayerPosition;
            Assert.Equal(new Vector3(0f, 1.6f, -2f), eye);

            ShotResult blocked = Fire(room, eye, new Vector3(-2f, 1f, 2f) - eye, WeaponId.Pistol, hidden, exposed);
            ShotResult hit = Fire(room, eye, new Vector3(1.5f, 1f, 0.5f) - eye, WeaponId.Pistol, hidden, exposed);

            Assert.Equal(ShotHitKind.World, blocked.Kind);
            Assert.Equal(0.8f, blocked.Point.Z, 3);
            Assert.Equal(0f, blocked.Damage);
            Assert.Equal(ShotHitKind.Robot, hit.Kind);
            Assert.Equal(2u, hit.RobotId);
            Assert.Equal(20f, hit.Damage);

            // Sans la bibliothèque (obstacle retiré de la grille), le même tir touche le robot caché.
            var bare = new FakeWorldGeometry(-2.4f, -2.6f, 2.4f, 2.6f);
            Assert.Equal(1u, Fire(bare, eye, new Vector3(-2f, 1f, 2f) - eye, WeaponId.Pistol, hidden, exposed).RobotId);
        }

        /// <summary>Sol nu : aucun obstacle pour un tir horizontal.</summary>
        private static FakeWorldGeometry Open() => new FakeWorldGeometry(-5f, -5f, 5f, 5f);

        /// <summary>Sol nu et mur de 3 m de haut dont la face côté joueur est en z = <paramref name="z"/>.</summary>
        private static FakeWorldGeometry Wall(float z)
        {
            FakeWorldGeometry world = Open();
            world.AddBox(new Vector3(-5f, 0f, z), new Vector3(5f, 3f, z + 0.2f));
            return world;
        }

        private static ShotTarget Soldier(uint id, float z, bool targetable = true)
        {
            return ShotTarget.FromRobot(id, new Vector3(0f, 0f, z), Config.Robots[RobotType.Soldier], targetable);
        }

        private static ShotResult Fire(
            IWorldGeometry geometry, Vector3 origin, Vector3 direction, WeaponId weapon, params ShotTarget[] targets)
        {
            return ShotResolver.Resolve(geometry, origin, direction, MaxDistance, targets, Config.Weapons, Config.Weapons[weapon]);
        }
    }
}
