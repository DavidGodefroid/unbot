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

        [Theory]
        [InlineData(RobotType.Scout, 0.3f, 0.4f, 0.1f, 0.2f)]
        [InlineData(RobotType.Soldier, 0.35f, 1.7f, 0.12f, 1.55f)]
        [InlineData(RobotType.Brute, 0.6f, 2.1f, 0.15f, 1.4f)]
        public void Target_is_built_from_the_robot_config(
            RobotType type, float bodyRadius, float bodyHeight, float weakRadius, float weakHeight)
        {
            RobotConfig robot = CombatTestData.Config.Robots[type];
            var position = new Vector3(1f, 2f, 3f);

            ShotTarget target = ShotTarget.FromRobot(9, position, robot, targetable: true);

            Assert.Equal(9u, target.RobotId);
            Assert.Equal(position, target.Position);
            Assert.Equal(bodyRadius, target.BodyRadiusMeters);
            Assert.Equal(bodyHeight, target.BodyHeightMeters);
            Assert.Equal(weakRadius, target.WeakPointRadiusMeters);
            Assert.Equal(new Vector3(1f, 2f + weakHeight, 3f), target.WeakPointCenter);
            Assert.True(target.Targetable);
            Assert.False(ShotTarget.FromRobot(9, position, robot, targetable: false).Targetable);
        }
    }
}
