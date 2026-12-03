using System;
using System.Numerics;
using Game.AR.TierD;
using NUnit.Framework;

namespace Game.AR.Tests.TierD
{
    /// <summary>Pose 3DoF du niveau D (ADR 0016, point 4). Sans Unity.</summary>
    public sealed class OrientationPoseTests
    {
        /// <summary>Valeurs de départ de <c>balance/tier_d.json</c> (ADR 0016, point 15).</summary>
        internal static TierDSettings Settings() => new TierDSettings
        {
            EyeHeightMeters = 1.4f,
            ArenaRadiusMeters = 15f,
            PlayableAreaSquareMeters = 60f,
            CameraVerticalFovDegrees = 60f,
            MotionPauseWindowSeconds = 1f,
            MotionPauseAccelStdMps2 = 1.5f,
            MotionPauseStillSeconds = 1f,
            SensorTimeoutSeconds = 0.5f,
            MinLuminance = 0.05f,
            DarkSeconds = 1f,
        };

        // Téléphone en portrait, écran face au joueur, caméra arrière vers le nord : X du téléphone
        // à l'est, Y vers le haut, Z (sortant de l'écran) vers le sud. Rotation de +90° autour de X.
        static readonly Quaternion UprightNorth = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f);

        static Quaternion Turned(float degreesClockwiseSeenFromAbove, Quaternion device) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -degreesClockwiseSeenFromAbove * MathF.PI / 180f) * device;

        static void AreClose(Vector3 expected, Vector3 actual, string message = null)
        {
            Assert.Less(Vector3.Distance(expected, actual), 1e-4f, $"{message} attendu {expected}, obtenu {actual}");
        }

        [Test]
        public void UprightFacingNorthLooksAlongGameForwardWithTheImageUp()
        {
            Quaternion game = DeviceAttitude.ToGame(UprightNorth).Value;
            AreClose(Vector3.UnitZ, Vector3.Transform(Vector3.UnitZ, game), "visée");
            AreClose(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, game), "haut de l'image");
            AreClose(Vector3.UnitX, Vector3.Transform(Vector3.UnitX, game), "droite de l'écran");
        }

        [Test]
        public void TurningRightTowardsTheEastLooksAlongGameRight()
        {
            Quaternion game = DeviceAttitude.ToGame(Turned(90f, UprightNorth)).Value;
            AreClose(Vector3.UnitX, Vector3.Transform(Vector3.UnitZ, game), "à l'est, à droite du nord");
            AreClose(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, game));
        }

        [Test]
        public void FlatScreenUpLooksDownAndTiltingUpLooksUp()
        {
            Quaternion flat = DeviceAttitude.ToGame(Quaternion.Identity).Value;
            AreClose(-Vector3.UnitY, Vector3.Transform(Vector3.UnitZ, flat), "caméra arrière vers le sol");
            AreClose(Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, flat), "haut du téléphone vers le nord");

            Quaternion tilted = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 30f * MathF.PI / 180f) * UprightNorth;
            Vector3 aim = Vector3.Transform(Vector3.UnitZ, DeviceAttitude.ToGame(tilted).Value);
            Assert.AreEqual(0.5f, aim.Y, 1e-4f, "téléphone basculé de 30° vers l'arrière : on vise 30° plus haut");
        }

        [Test]
        public void UnusableQuaternionsAreRejected()
        {
            Assert.IsNull(DeviceAttitude.ToGame(new Quaternion(0f, 0f, 0f, 0f)));
            Assert.IsNull(DeviceAttitude.ToGame(new Quaternion(float.NaN, 0f, 0f, 1f)));
            Assert.IsNotNull(DeviceAttitude.ToGame(new Quaternion(0f, 0f, 0f, 2f)), "normalisé");
        }

        [Test]
        public void PositionIsFixedAtEyeHeightAndVelocityIsZero()
        {
            var pose = new OrientationPose(Settings());
            pose.AddSample(1.0, Turned(45f, UprightNorth));
            pose.Tick(1.0);
            Assert.AreEqual(new Vector3(0f, 1.4f, 0f), pose.Position);
            Assert.AreEqual(Vector3.Zero, pose.Velocity);
            Assert.IsTrue(pose.IsTracking);
            Assert.IsTrue(pose.IsLightSufficient);
        }

        [Test]
        public void ASilentSensorStopsTrackingAfterTheTimeout()
        {
            var pose = new OrientationPose(Settings());
            pose.Tick(0.0);
            Assert.IsFalse(pose.IsTracking, "aucun échantillon");
            pose.AddSample(10.0, UprightNorth);
            pose.Tick(10.5);
            Assert.IsTrue(pose.IsTracking, "0,5 s : encore tenu");
            pose.AddSample(10.0, Turned(90f, UprightNorth));
            pose.Tick(10.51);
            Assert.IsFalse(pose.IsTracking, "un échantillon répété ne compte pas");
            AreClose(Vector3.UnitZ, Vector3.Transform(Vector3.UnitZ, pose.Rotation), "ni ne change l'orientation");
            pose.AddSample(10.6, UprightNorth);
            pose.Tick(10.6);
            Assert.IsTrue(pose.IsTracking, "le capteur reparle");
        }

        [Test]
        public void RecenterBringsTheCurrentHeadingToGameForwardAndKeepsTheTilt()
        {
            var pose = new OrientationPose(Settings());
            Quaternion tiltedEast = Turned(90f, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * MathF.PI / 180f) * UprightNorth);
            pose.AddSample(1.0, tiltedEast);
            Vector3 before = Vector3.Transform(Vector3.UnitZ, pose.Rotation);
            Assert.Greater(before.X, 0.9f, "à l'est avant recentrage");

            pose.Recenter();
            Vector3 after = Vector3.Transform(Vector3.UnitZ, pose.Rotation);
            Assert.AreEqual(0f, after.X, 1e-4f);
            Assert.Greater(after.Z, 0.9f, "face à +Z");
            Assert.AreEqual(before.Y, after.Y, 1e-4f, "inclinaison gardée");

            pose.AddSample(2.0, UprightNorth);
            AreClose(-Vector3.UnitX, Vector3.Transform(Vector3.UnitZ, pose.Rotation), "revenir au nord, c'est tourner de 90° à gauche");
        }

        [Test]
        public void RecenterWhileAimingStraightDownUsesTheTopOfThePhone()
        {
            var pose = new OrientationPose(Settings());
            pose.AddSample(1.0, Turned(90f, Quaternion.Identity));
            pose.Recenter();
            AreClose(Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, pose.Rotation), "haut du téléphone face au monde");
        }

        [Test]
        public void MissingSettingsAreRejected()
        {
            Assert.Throws<ArgumentException>(() => new OrientationPose(new TierDSettings()));
            TierDSettings settings = Settings();
            settings.MinLuminance = 1.5f;
            Assert.Throws<ArgumentException>(() => settings.ValidatedCopy());
        }
    }
}
