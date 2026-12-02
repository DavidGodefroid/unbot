using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Xunit;

namespace Game.Core.Tests.Combat
{
    /// <summary>Volumes de touche : cylindre vertical du corps, sphère du point faible.</summary>
    public class RayIntersectionTests
    {
        // Corps du Soldat de robots.json : rayon 0,35 m, hauteur 1,7 m, posé en (0, 0, 5).
        private const float Radius = 0.35f;
        private const float Height = 1.7f;

        private static readonly Vector3 Base = new Vector3(0f, 0f, 5f);

        [Theory]
        [InlineData(0f, 1f, 0f, 0f, 0f, 1f, 4.65f)] // de face, à mi-hauteur
        [InlineData(0f, 4f, 5f, 0f, -1f, 0f, 2.3f)] // vertical, par le sommet
        [InlineData(0f, -2f, 5f, 0f, 1f, 0f, 2f)] // vertical, par la base
        [InlineData(0f, 1f, 5f, 0f, 0f, 1f, 0f)] // origine dans le corps
        [InlineData(3f, 1f, 5f, -1f, 0f, 0f, 2.65f)] // de côté
        public void Ray_enters_the_cylinder(float ox, float oy, float oz, float dx, float dy, float dz, float expected)
        {
            bool hit = RayIntersection.Cylinder(
                new Vector3(ox, oy, oz), new Vector3(dx, dy, dz), Base, Radius, Height, out float distance);

            Assert.True(hit);
            Assert.Equal(expected, distance, 4);
        }

        [Theory]
        [InlineData(0.5f, 1f, 0f, 0f, 0f, 1f)] // passe à côté
        [InlineData(0f, 1f, 0f, 0f, 0f, -1f)] // robot derrière le tireur
        [InlineData(0f, 1.8f, 0f, 0f, 0f, 1f)] // horizontal au-dessus du sommet
        [InlineData(0f, -0.1f, 0f, 0f, 0f, 1f)] // horizontal sous la base
        [InlineData(1f, 4f, 5f, 0f, -1f, 0f)] // vertical à côté
        [InlineData(0f, 4f, 5f, 0f, 1f, 0f)] // vertical, s'éloigne
        public void Ray_misses_the_cylinder(float ox, float oy, float oz, float dx, float dy, float dz)
        {
            Assert.False(RayIntersection.Cylinder(
                new Vector3(ox, oy, oz), new Vector3(dx, dy, dz), Base, Radius, Height, out _));
        }

        [Fact]
        public void A_diagonal_ray_passing_over_the_edge_enters_through_the_side()
        {
            // De (0, 3, 3) vers (0, -1, 1) : atteint y = 1,7 en z = 4,3, hors du disque ; entre par le flanc en z = 4,65.
            Vector3 dir = Vector3.Normalize(new Vector3(0f, -1f, 1f));

            Assert.True(RayIntersection.Cylinder(new Vector3(0f, 3f, 3f), dir, Base, Radius, Height, out float distance));
            Assert.Equal(1.65f * 1.41421356f, distance, 4);
        }

        [Fact]
        public void An_oblique_ray_enters_through_the_top_disc()
        {
            // De (0, 3, 4,5) vers (0, -1, 0,5) : atteint le sommet (y = 1,7) en z = 5,15, à 0,15 m de l'axe.
            Vector3 dir = Vector3.Normalize(new Vector3(0f, -1f, 0.5f));
            var origin = new Vector3(0f, 3f, 4.5f);

            Assert.True(RayIntersection.Cylinder(origin, dir, Base, Radius, Height, out float distance));
            Vector3 entry = origin + (dir * distance);
            Assert.Equal(1.7f, entry.Y, 4);
            Assert.Equal(5.15f, entry.Z, 4);
            Assert.Equal(1.3f * 1.118034f, distance, 4);
        }

        [Fact]
        public void A_tangent_ray_is_the_boundary_between_hit_and_miss()
        {
            // Rayon horizontal le long de z, décalé en x : touche jusqu'au rayon du corps (0,35 m), pas au-delà.
            Assert.True(RayIntersection.Cylinder(new Vector3(0.349f, 1f, 0f), Vector3.UnitZ, Base, Radius, Height, out float inside));
            Assert.False(RayIntersection.Cylinder(new Vector3(0.351f, 1f, 0f), Vector3.UnitZ, Base, Radius, Height, out _));
            Assert.Equal(5f, inside, 1);

            // Tangence exacte : l'arrondi décide, mais la distance reste finie et proche de 5 m.
            if (RayIntersection.Cylinder(new Vector3(0.35f, 1f, 0f), Vector3.UnitZ, Base, Radius, Height, out float tangent))
            {
                Assert.Equal(5f, tangent, 1);
            }

            // Même frontière pour la sphère du point faible (0,12 m).
            var center = new Vector3(0f, 1.55f, 5f);
            Assert.True(RayIntersection.Sphere(new Vector3(0.119f, 1.55f, 0f), Vector3.UnitZ, center, 0.12f, out float grazing));
            Assert.False(RayIntersection.Sphere(new Vector3(0.121f, 1.55f, 0f), Vector3.UnitZ, center, 0.12f, out _));
            Assert.Equal(5f, grazing, 1);
        }

        [Theory]
        [InlineData(0f, 1.55f, 0f, 0f, 0f, 1f, true, 4.88f)] // point faible du Soldat : 0,12 m à 1,55 m
        [InlineData(0f, 1.55f, 5f, 0f, 0f, 1f, true, 0f)] // origine dans la sphère
        [InlineData(0f, 1.7f, 0f, 0f, 0f, 1f, false, 0f)] // passe au-dessus
        [InlineData(0f, 1.55f, 6f, 0f, 0f, 1f, false, 0f)] // sphère derrière le tireur
        public void Ray_against_the_weak_point_sphere(
            float ox, float oy, float oz, float dx, float dy, float dz, bool expectedHit, float expected)
        {
            bool hit = RayIntersection.Sphere(
                new Vector3(ox, oy, oz), new Vector3(dx, dy, dz), new Vector3(0f, 1.55f, 5f), 0.12f, out float distance);

            Assert.Equal(expectedHit, hit);
            Assert.Equal(expected, distance, 4);
        }

        // La base du cylindre est la position d'un robot au sol ; celle d'un robot volant est une
        // demi-hauteur de corps sous sa position, qui est le centre de son corps.
        [Theory]
        [InlineData(RobotType.Scout, 0.3f, 0.4f, 0.1f, 0.2f, -0.2f)]
        [InlineData(RobotType.Soldier, 0.35f, 1.7f, 0.12f, 1.55f, 0f)]
        [InlineData(RobotType.Brute, 0.6f, 2.1f, 0.15f, 1.4f, 0f)]
        public void Target_is_built_from_the_robot_config(
            RobotType type, float bodyRadius, float bodyHeight, float weakRadius, float weakHeight, float baseOffset)
        {
            RobotConfig robot = CombatTestData.Config.Robots[type];
            var position = new Vector3(1f, 2f, 3f);

            ShotTarget target = ShotTarget.FromRobot(9, position, robot, targetable: true);

            Assert.Equal(9u, target.RobotId);
            Assert.Equal(1f, target.Position.X);
            Assert.Equal(2f + baseOffset, target.Position.Y, 5);
            Assert.Equal(3f, target.Position.Z);
            Assert.Equal(bodyRadius, target.BodyRadiusMeters);
            Assert.Equal(bodyHeight, target.BodyHeightMeters);
            Assert.Equal(weakRadius, target.WeakPointRadiusMeters);
            Assert.Equal(2f + baseOffset + weakHeight, target.WeakPointCenter.Y, 5);
            Assert.Equal(1f, target.WeakPointCenter.X);
            Assert.Equal(3f, target.WeakPointCenter.Z);
            Assert.True(target.Targetable);
            Assert.False(ShotTarget.FromRobot(9, position, robot, targetable: false).Targetable);
        }
    }
}
