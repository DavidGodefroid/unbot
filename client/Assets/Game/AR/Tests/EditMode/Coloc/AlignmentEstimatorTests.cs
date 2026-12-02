using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Fenêtre d'observations et seuils de rejet de l'annexe E (3 cm, 2°).</summary>
    public sealed class AlignmentEstimatorTests
    {
        static Pose Shifted(Pose pose, Vector3 offset)
        {
            return new Pose(pose.Position + offset, pose.Rotation);
        }

        static Pose Turned(Pose pose, float degrees)
        {
            Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * ColocTestKit.Degree);
            return new Pose(pose.Position, Quaternion.Normalize(yaw * pose.Rotation));
        }

        [Test]
        public void WindowFillsAfterTheRequiredNumberOfImages()
        {
            var estimator = new AlignmentEstimator();
            Assert.IsFalse(estimator.TryCompute(out YawTransform empty));
            Assert.AreEqual(0f, empty.Yaw);
            for (int i = 0; i < 9; i++)
            {
                Assert.AreEqual(ObservationResult.Accepted, estimator.Add(ColocTestKit.CodeInH(), ColocTestKit.CodeInJ()));
            }

            Assert.IsFalse(estimator.IsFull);
            estimator.Add(ColocTestKit.CodeInH(), ColocTestKit.CodeInJ());
            Assert.IsTrue(estimator.IsFull);
            Assert.IsTrue(estimator.TryCompute(out YawTransform found));
            Assert.AreEqual(ColocTestKit.TrueJToH.Yaw, found.Yaw, 1e-4f);
            Assert.Less(Vector3.Distance(ColocTestKit.TrueJToH.Translation, found.Translation), 1e-3f);

            estimator.Clear();
            Assert.AreEqual(0, estimator.Count);
        }

        [TestCase(0.025f, true)]
        [TestCase(0.035f, false)]
        public void ImageFartherThanThreeCentimetresRejectsTheWindow(float shift, bool accepted)
        {
            // Neuf images exactes et une décalée : la moyenne bouge d'un dixième du décalage,
            // l'image décalée s'en écarte des neuf dixièmes.
            var estimator = new AlignmentEstimator();
            for (int i = 0; i < 9; i++)
            {
                estimator.Add(ColocTestKit.CodeInH(), ColocTestKit.CodeInJ());
            }

            float spread = shift / 0.9f;
            estimator.Add(ColocTestKit.CodeInH(), Shifted(ColocTestKit.CodeInJ(), new Vector3(spread, 0f, 0f)));
            Assert.AreEqual(accepted, estimator.TryCompute(out _));
            Assert.AreEqual(shift, estimator.LastPositionSpread, 1e-4f);
        }

        [TestCase(1.8f, true)]
        [TestCase(2.2f, false)]
        public void ImageTurnedMoreThanTwoDegreesRejectsTheWindow(float degrees, bool accepted)
        {
            // Une image tournée autour du centre du code : seule sa rotation s'écarte, la
            // position du code reste exacte. Écart à 5 m d'un lacet de 2° : 17 cm.
            var settings = new ColocalizationSettings { MaxPositionSpread = 1f };
            var estimator = new AlignmentEstimator(settings);
            estimator.Add(ColocTestKit.CodeInH(), ColocTestKit.CodeInJ());
            estimator.Add(ColocTestKit.CodeInH(), Turned(ColocTestKit.CodeInJ(), 2f * degrees));
            Assert.AreEqual(accepted, estimator.TryCompute(out _));
            Assert.AreEqual(degrees * ColocTestKit.Degree, estimator.LastAngleSpread, 1e-4f);
        }

        [Test]
        public void TiltedImageIsIgnored()
        {
            var estimator = new AlignmentEstimator();
            Pose inJ = ColocTestKit.CodeInJ();
            var tilted = new Pose(inJ.Position, Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 6f * ColocTestKit.Degree) * inJ.Rotation));
            Assert.AreEqual(ObservationResult.RejectedTilt, estimator.Add(ColocTestKit.CodeInH(), tilted));
            Assert.AreEqual(0, estimator.Count);
            var slight = new Pose(inJ.Position, Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 4f * ColocTestKit.Degree) * inJ.Rotation));
            Assert.AreEqual(ObservationResult.Accepted, estimator.Add(ColocTestKit.CodeInH(), slight));
        }

        [Test]
        public void YawsAroundHalfTurnAreAveragedOnTheCircle()
        {
            // Lacets de +179° et -179° : la moyenne vaut 180°, pas 0°.
            var truth = new YawTransform(MathF.PI, Vector3.Zero);
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = truth.ApplyInverse(inH);
            var estimator = new AlignmentEstimator();
            estimator.Add(inH, Turned(inJ, 1f));
            estimator.Add(inH, Turned(inJ, -1f));
            Assert.IsTrue(estimator.TryCompute(out YawTransform found));
            Assert.AreEqual(MathF.PI, MathF.Abs(found.Yaw), 1e-4f);
        }

        [Test]
        public void SettingsOutOfRangeAreRefused()
        {
            Assert.Throws<ArgumentException>(() => new AlignmentEstimator(new ColocalizationSettings { RequiredSamples = 0 }));
            Assert.Throws<ArgumentException>(() => new AlignmentEstimator(new ColocalizationSettings { MaxPositionSpread = 0f }));
            Assert.Throws<ArgumentException>(() => new AlignmentEstimator(new ColocalizationSettings { MaxAngleSpread = float.NaN }));
            Assert.Throws<ArgumentException>(() => new AlignmentEstimator(new ColocalizationSettings { MaxTilt = -1f }));
        }
    }
}
