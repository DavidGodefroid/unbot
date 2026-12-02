using System;
using System.Numerics;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class ScreenProjectionTests
    {
        // Portrait : 60° de haut, écran deux fois plus haut que large.
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);
        private static readonly Vector3 Eye = new Vector3(1f, 1.6f, -2f);

        private static Vector3 At(float rightDegrees, float upDegrees, float distance = 5f)
        {
            float yaw = rightDegrees * MathF.PI / 180f;
            float pitch = upDegrees * MathF.PI / 180f;
            return Eye + (distance * new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch)));
        }

        private static EdgeArrow Arrow(Vector3 point, Quaternion? rotation = null)
        {
            return ScreenProjection.ArrowTo(Eye, rotation ?? Quaternion.Identity, Portrait, point, 0.1f);
        }

        [Test]
        public void A_point_straight_ahead_is_at_the_centre_of_the_screen()
        {
            Assert.IsTrue(ScreenProjection.TryProject(Eye, Quaternion.Identity, Portrait, At(0f, 0f), out Vector2 screen));
            Assert.AreEqual(0f, screen.X, 1e-5f);
            Assert.AreEqual(0f, screen.Y, 1e-5f);
        }

        [Test]
        public void The_frame_is_narrower_than_tall_in_portrait()
        {
            // Demi-champ horizontal : atan(tan 30° × 0,5) = 16,1°.
            Assert.IsTrue(ScreenProjection.TryProject(Eye, Quaternion.Identity, Portrait, At(15f, 0f), out Vector2 right));
            Assert.AreEqual(MathF.Tan(15f * MathF.PI / 180f) / (MathF.Tan(MathF.PI / 6f) * 0.5f), right.X, 1e-4f);
            Assert.IsFalse(ScreenProjection.TryProject(Eye, Quaternion.Identity, Portrait, At(17f, 0f), out _));
            Assert.IsTrue(ScreenProjection.TryProject(Eye, Quaternion.Identity, Portrait, At(0f, 29f), out Vector2 up));
            Assert.Greater(up.Y, 0.9f);
            Assert.IsFalse(ScreenProjection.TryProject(Eye, Quaternion.Identity, Portrait, At(0f, 31f), out _));
            Assert.IsFalse(ScreenProjection.TryProject(Eye, Quaternion.Identity, Portrait, At(180f, 0f), out _), "derrière");
        }

        [Test]
        public void An_arrow_points_left_for_a_point_on_the_left_and_sits_on_the_left_edge()
        {
            EdgeArrow arrow = Arrow(At(-60f, 0f));
            Assert.AreEqual(-1f, arrow.Direction.X, 1e-5f);
            Assert.AreEqual(0f, arrow.Direction.Y, 1e-5f);
            Assert.AreEqual(-0.9f, arrow.Position.X, 1e-5f);
            Assert.AreEqual(0f, arrow.Position.Y, 1e-5f);
            Assert.AreEqual(180f, MathF.Abs(arrow.AngleDegrees), 1e-3f);
        }

        [Test]
        public void An_arrow_points_up_for_a_point_above_and_down_for_a_point_at_the_feet()
        {
            EdgeArrow above = Arrow(At(0f, 70f));
            Assert.AreEqual(1f, above.Direction.Y, 1e-5f);
            Assert.AreEqual(0.9f, above.Position.Y, 1e-5f);
            Assert.AreEqual(90f, above.AngleDegrees, 1e-3f);
            EdgeArrow below = Arrow(At(0f, -70f));
            Assert.AreEqual(-0.9f, below.Position.Y, 1e-5f);
            Assert.AreEqual(-90f, below.AngleDegrees, 1e-3f);
        }

        [Test]
        public void A_point_behind_gets_an_arrow_on_the_side_where_it_is()
        {
            EdgeArrow behindLeft = Arrow(At(-150f, 0f));
            Assert.AreEqual(-1f, behindLeft.Direction.X, 1e-5f);
            EdgeArrow behindRight = Arrow(At(150f, 0f));
            Assert.AreEqual(1f, behindRight.Direction.X, 1e-5f);
            Assert.AreEqual(0.9f, behindRight.Position.X, 1e-5f);
        }

        [Test]
        public void A_point_in_the_axis_or_on_the_camera_has_no_direction_and_the_forced_arrow_points_up()
        {
            Vector3 behind = Eye - (3f * Vector3.UnitZ);
            foreach (Vector3 point in new[] { behind, Eye + (3f * Vector3.UnitZ), Eye })
            {
                Assert.IsFalse(ScreenProjection.TryArrowTo(Eye, Quaternion.Identity, Portrait, point, 0.1f, out _), $"{point}");
            }

            // Flèche rouge d'un robot exactement derrière : vers le haut, au bord haut, jamais NaN.
            EdgeArrow arrow = Arrow(behind);
            Assert.AreEqual(new Vector2(0f, 1f), arrow.Direction);
            Assert.AreEqual(0f, arrow.Position.X, 1e-5f);
            Assert.AreEqual(0.9f, arrow.Position.Y, 1e-5f);
            Assert.AreEqual(90f, arrow.AngleDegrees, 1e-4f);
            EdgeArrow atEye = Arrow(Eye);
            Assert.IsFalse(float.IsNaN(atEye.Position.X + atEye.Position.Y + atEye.AngleDegrees));

            // Hors de l'axe, TryArrowTo rend la même flèche qu'ArrowTo.
            Assert.IsTrue(ScreenProjection.TryArrowTo(Eye, Quaternion.Identity, Portrait, At(-150f, 0f), 0.1f, out EdgeArrow side));
            Assert.AreEqual(Arrow(At(-150f, 0f)).Direction, side.Direction);
        }

        [Test]
        public void A_diagonal_arrow_stops_at_the_first_edge_it_meets()
        {
            // 45° à l'écran : en portrait le bord latéral est atteint avant le bord haut.
            Vector3 local = new Vector3(1f, 1f, -1f);
            EdgeArrow arrow = Arrow(Eye + local);
            Assert.AreEqual(45f, arrow.AngleDegrees, 1e-3f);
            Assert.AreEqual(0.9f, arrow.Position.X, 1e-5f);
            Assert.AreEqual(0.45f, arrow.Position.Y, 1e-5f);
        }

        [Test]
        public void The_arrow_follows_the_rotation_of_the_camera()
        {
            // Caméra tournée de 90° vers +X : un point en +Z est alors à gauche, un point en −Z à droite.
            Quaternion facingX = Quaternion.CreateFromYawPitchRoll(MathF.PI / 2f, 0f, 0f);
            Assert.AreEqual(-1f, Arrow(Eye + (4f * Vector3.UnitZ), facingX).Direction.X, 1e-5f);
            Assert.AreEqual(1f, Arrow(Eye - (4f * Vector3.UnitZ), facingX).Direction.X, 1e-5f);
            Assert.IsTrue(ScreenProjection.TryProject(Eye, facingX, Portrait, Eye + (4f * Vector3.UnitX), out _));

            // Caméra penchée vers le sol : l'horizon passe au-dessus de l'écran.
            Quaternion down = Quaternion.CreateFromYawPitchRoll(0f, MathF.PI / 3f, 0f);
            Assert.Greater(Vector3.Transform(Vector3.UnitZ, down).Y, -0.9f);
            Assert.Less(Vector3.Transform(Vector3.UnitZ, down).Y, -0.8f);
            Assert.AreEqual(90f, Arrow(Eye + (4f * Vector3.UnitZ), down).AngleDegrees, 1e-3f);
        }
    }
}
