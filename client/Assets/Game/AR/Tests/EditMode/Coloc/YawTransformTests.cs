using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>
    /// Annexe G : « La colocalisation a un test avec deux repères décalés d'une transformation
    /// connue. » Le repère J est le repère H décalé de <see cref="ColocTestKit.TrueJToH"/>.
    /// </summary>
    public sealed class YawTransformTests
    {
        const float Millimetre = 0.001f;
        const float TenthOfDegree = 0.1f * ColocTestKit.Degree;

        [Test]
        public void TwoFramesOffsetByAKnownTransformAreAligned()
        {
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = ColocTestKit.CodeInJ();

            YawTransform found = YawTransform.FromCodePoses(inH, inJ, out Vector3 tilt);

            Assert.AreEqual(ColocTestKit.TrueJToH.Yaw, found.Yaw, TenthOfDegree);
            Assert.Less(Vector3.Distance(ColocTestKit.TrueJToH.Translation, found.Translation), Millimetre);
            Assert.Less(tilt.Length(), TenthOfDegree);

            // Tout point et toute pose du repère J tombent à leur place dans H, et retour.
            foreach (Vector3 p in ColocTestKit.RingAround(inJ.Position, 5f))
            {
                Assert.Less(Vector3.Distance(ColocTestKit.TrueJToH.Apply(p), found.Apply(p)), Millimetre);
                Assert.Less(Vector3.Distance(p, found.ApplyInverse(found.Apply(p))), Millimetre);
            }

            Pose mapped = found.Apply(inJ);
            Assert.Less(Vector3.Distance(inH.Position, mapped.Position), Millimetre);
            Assert.Less(ColocTestKit.AngleBetween(inH.Rotation, mapped.Rotation), TenthOfDegree);
            Pose back = found.ApplyInverse(mapped);
            Assert.Less(ColocTestKit.AngleBetween(inJ.Rotation, back.Rotation), TenthOfDegree);
        }

        [TestCase(0f)]
        [TestCase(179.5f)]
        [TestCase(-179.5f)]
        [TestCase(-90f)]
        public void YawIsRecoveredOverTheWholeCircle(float degrees)
        {
            var truth = new YawTransform(degrees * ColocTestKit.Degree, new Vector3(-3f, 0.2f, 4f));
            Pose inH = ColocTestKit.CodeInH();
            YawTransform found = YawTransform.FromCodePoses(inH, truth.ApplyInverse(inH), out _);
            Assert.AreEqual(0f, YawTransform.WrapAngle(found.Yaw - truth.Yaw), TenthOfDegree);
            Assert.Less(Vector3.Distance(truth.Translation, found.Translation), Millimetre);
        }

        [Test]
        public void FullRotationMapsTheCodeOfJOntoTheCodeOfH()
        {
            // T = P_H × inverse(P_J) : appliquée à l'orientation du code dans J, elle rend
            // celle du code dans H. Vérifie l'ordre de la multiplication des quaternions.
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = ColocTestKit.CodeInJ();
            Quaternion t = YawTransform.FullRotation(inH, inJ);
            Assert.Less(ColocTestKit.AngleBetween(inH.Rotation, t * inJ.Rotation), TenthOfDegree);
            Assert.Less(ColocTestKit.AngleBetween(ColocTestKit.TrueJToH.Rotation, t), TenthOfDegree);
        }

        [Test]
        public void TiltBetweenTheFramesIsRemovedAndReported()
        {
            // Le code de J est vu penché de 3° autour d'un axe horizontal : le lacet et le
            // centre du code restent exacts, l'inclinaison retirée vaut 3°.
            Pose inH = ColocTestKit.CodeInH();
            Pose inJ = ColocTestKit.CodeInJ();
            Quaternion tilt3 = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 0f, 0.5f)), 3f * ColocTestKit.Degree);
            var tilted = new Pose(inJ.Position, Quaternion.Normalize(tilt3 * inJ.Rotation));

            YawTransform found = YawTransform.FromCodePoses(inH, tilted, out Vector3 tilt);

            Assert.AreEqual(3f * ColocTestKit.Degree, tilt.Length(), TenthOfDegree);
            Assert.AreEqual(0f, tilt.Y);
            Assert.AreEqual(ColocTestKit.TrueJToH.Yaw, found.Yaw, 0.2f * ColocTestKit.Degree);
            Assert.Less(Vector3.Distance(inH.Position, found.Apply(inJ.Position)), Millimetre);
        }

        [Test]
        public void HalfTurnAroundAHorizontalAxisHasNoYaw()
        {
            float yaw = YawTransform.YawOf(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI), out float tilt);
            Assert.AreEqual(0f, yaw);
            Assert.AreEqual(MathF.PI, tilt, 1e-5f);
        }

        [Test]
        public void AnglesAreWrappedIntoMinusPiPi()
        {
            Assert.AreEqual(MathF.PI, YawTransform.WrapAngle(-MathF.PI), 1e-6f);
            Assert.AreEqual(-0.5f, YawTransform.WrapAngle((2f * MathF.PI) - 0.5f), 1e-5f);
            Assert.AreEqual(0.25f, YawTransform.WrapAngle(0.25f - (4f * MathF.PI)), 1e-5f);
        }
    }
}
