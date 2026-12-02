using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Pose du code affiché par l'hôte, déduite de la pose de sa caméra.</summary>
    public sealed class CodeOnScreenTests
    {
        static void AreClose(Vector3 expected, Vector3 actual)
        {
            Assert.Less(Vector3.Distance(expected, actual), 1e-5f, $"attendu {expected}, obtenu {actual}");
        }

        [Test]
        public void ImageAxesFollowTheScreen()
        {
            Quaternion c = CodeOnScreen.CameraToImage;
            AreClose(Vector3.UnitX, Vector3.Transform(Vector3.UnitX, c));
            AreClose(-Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, c));
            AreClose(Vector3.UnitY, Vector3.Transform(Vector3.UnitZ, c));
        }

        [Test]
        public void UprightPhoneShowsAVerticalCodeFacingAwayFromItsCamera()
        {
            // Caméra à l'identité : elle regarde vers +Z, l'écran vers -Z. Le code est vertical,
            // sa normale vers -Z, son haut vers +Y.
            Pose code = CodeOnScreen.CodePose(new Pose(Vector3.Zero, Quaternion.Identity), Vector3.Zero, Vector2.Zero);
            AreClose(-Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, code.Rotation));
            AreClose(Vector3.UnitY, Vector3.Transform(Vector3.UnitZ, code.Rotation));
            float yaw = YawTransform.YawOf(code.Rotation, out float tilt);
            Assert.AreEqual(0f, yaw, 1e-5f);
            Assert.AreEqual(90f * ColocTestKit.Degree, tilt, 1e-4f);
        }

        [Test]
        public void OffsetsAreAppliedInTheAxesOfTheCamera()
        {
            // Caméra tournée d'un quart de tour : sa droite (X) est -Z du repère, son haut
            // reste Y. Centre de l'écran 6 cm sous la caméra et 8 mm derrière ; code 2 cm à
            // droite du centre de l'écran.
            Quaternion quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 90f * ColocTestKit.Degree);
            var camera = new Pose(new Vector3(1f, 1.5f, 2f), quarter);
            Pose code = CodeOnScreen.CodePose(camera, new Vector3(0f, -0.06f, -0.008f), new Vector2(0.02f, 0f));
            AreClose(new Vector3(1f - 0.008f, 1.44f, 2f - 0.02f), code.Position);
            AreClose(Vector3.Transform(-Vector3.UnitZ, quarter), Vector3.Transform(Vector3.UnitY, code.Rotation));
        }
    }
}
