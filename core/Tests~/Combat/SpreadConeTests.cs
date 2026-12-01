using System;
using System.Numerics;
using Game.Core.Combat;
using Xunit;

namespace Game.Core.Tests.Combat
{
    public class SpreadConeTests
    {
        private const float ToleranceDegrees = 0.01f;

        public static TheoryData<float, float, float, float> Cones => new TheoryData<float, float, float, float>
        {
            // Dispersions de l'annexe A : pistolet 1°, fusil d'assaut 2° à 5°, précision 0,1° et 3°.
            { 0f, 0f, 1f, 1f },
            { 0f, 0f, 1f, 2f },
            { 1f, 0.2f, -0.5f, 5f },
            { 0f, 1f, 0f, 3f },
            { 0f, -1f, 0f, 3f },
            { -3f, 0.5f, 2f, 0.1f },
        };

        [Theory]
        [MemberData(nameof(Cones))]
        public void Every_direction_stays_inside_the_cone(float x, float y, float z, float spreadDegrees)
        {
            Vector3 forward = Vector3.Normalize(new Vector3(x, y, z));
            var random = new TestRandom(1234);
            float widest = 0f;

            for (int i = 0; i < 2000; i++)
            {
                Vector3 direction = SpreadCone.Sample(new Vector3(x, y, z), spreadDegrees, random);
                float angle = AngleDegrees(forward, direction);

                Assert.Equal(1f, direction.Length(), 4);
                Assert.True(angle <= spreadDegrees + ToleranceDegrees, $"{angle}° hors du cône de {spreadDegrees}°");
                widest = MathF.Max(widest, angle);
            }

            Assert.True(widest > spreadDegrees * 0.8f, $"le cône n'est pas rempli : {widest}° au plus");
        }

        [Fact]
        public void Same_seed_gives_the_same_shots()
        {
            var first = new TestRandom(42);
            var second = new TestRandom(42);
            var other = new TestRandom(43);
            bool differs = false;

            for (int i = 0; i < 100; i++)
            {
                Vector3 direction = SpreadCone.Sample(Vector3.UnitZ, 5f, first);
                Assert.Equal(direction, SpreadCone.Sample(Vector3.UnitZ, 5f, second));
                differs |= direction != SpreadCone.Sample(Vector3.UnitZ, 5f, other);
            }

            Assert.True(differs);
        }

        [Fact]
        public void Zero_spread_returns_the_axis_and_still_consumes_two_draws()
        {
            var random = new TestRandom(7);
            var reference = new TestRandom(7);
            reference.NextFloat();
            reference.NextFloat();

            Assert.Equal(Vector3.UnitX, SpreadCone.Sample(new Vector3(2f, 0f, 0f), 0f, random));
            Assert.Equal(reference.NextUInt(), random.NextUInt());
        }

        [Fact]
        public void Null_random_is_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => SpreadCone.Sample(Vector3.UnitZ, 1f, null!));
        }

        [Theory]
        [InlineData(0f, 0f, 0f)]
        [InlineData(float.NaN, 0f, 1f)]
        [InlineData(0f, float.PositiveInfinity, 0f)]
        [InlineData(float.MaxValue, float.MaxValue, 0f)]
        public void A_null_or_non_finite_axis_is_rejected_before_any_draw(float x, float y, float z)
        {
            var random = new TestRandom(7);
            var reference = new TestRandom(7);

            Assert.Throws<ArgumentException>(() => SpreadCone.Sample(new Vector3(x, y, z), 1f, random));
            Assert.Equal(reference.NextUInt(), random.NextUInt());
        }

        internal static float AngleDegrees(Vector3 a, Vector3 b)
        {
            // atan2 reste précis pour les très petits angles, contrairement à acos.
            return MathF.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * (180f / MathF.PI);
        }
    }
}
