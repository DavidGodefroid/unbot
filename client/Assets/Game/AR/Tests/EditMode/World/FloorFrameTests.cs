using System;
using System.Numerics;
using Game.AR.World;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Passage du repère de la session à celui du jeu.</summary>
    public sealed class FloorFrameTests
    {
        [Test]
        public void FramesCoincideUntilAFloorIsKnown()
        {
            var frame = new FloorFrame();
            var point = new Vector3(1f, 2f, -3f);
            Assert.IsFalse(frame.HasFloor);
            Assert.AreEqual(point, frame.ToGame(point));
            Assert.AreEqual(point, frame.ToSession(point));
        }

        [Test]
        public void FloorOfTheSessionIsAtHeightZeroInTheGame()
        {
            var frame = new FloorFrame();
            frame.SetFloor(-1.3f);
            Assert.IsTrue(frame.HasFloor);
            Assert.AreEqual(-1.3f, frame.FloorHeight);

            // Un point du sol de la session, puis la caméra tenue 1,5 m plus haut.
            Assert.AreEqual(new Vector3(2f, 0f, -4f), frame.ToGame(new Vector3(2f, -1.3f, -4f)));
            Assert.AreEqual(1.5f, frame.ToGame(new Vector3(0f, 0.2f, 0f)).Y, 1e-6f);
            Assert.AreEqual(-1.3f, frame.ToSession(Vector3.Zero).Y);

            var point = new Vector3(-0.7f, 0.9f, 5.1f);
            Vector3 back = frame.ToSession(frame.ToGame(point));
            Assert.AreEqual(point.X, back.X);
            Assert.AreEqual(point.Y, back.Y, 1e-6f);
            Assert.AreEqual(point.Z, back.Z);

            // X, Z et l'orientation ne changent pas : seul Y est décalé.
            Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.4f, -0.2f, 0.1f);
            Pose game = frame.ToGame(new Pose(point, rotation));
            Assert.AreEqual(rotation, game.Rotation);
            Assert.AreEqual(point.Y + 1.3f, game.Position.Y, 1e-6f);
            Assert.AreEqual(point.Y, frame.ToSession(game).Position.Y, 1e-6f);

            frame.SetFloor(0.25f);
            Assert.AreEqual(0f, frame.ToGame(new Vector3(0f, 0.25f, 0f)).Y);
        }
    }
}
