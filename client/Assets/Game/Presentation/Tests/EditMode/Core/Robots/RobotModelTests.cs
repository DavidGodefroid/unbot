using System;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotModelTests
    {
        private const float Tolerance = 1e-4f;

        private static RobotModel Empty() => new RobotModel(SimRig.Balance.Robots[RobotType.Soldier]);

        private static void AssertVector(Vector3 expected, Vector3 actual)
        {
            Assert.AreEqual(0f, Vector3.Distance(expected, actual), Tolerance, $"{expected} attendu, {actual} obtenu");
        }

        [Test]
        public void FromTo_turns_one_direction_onto_another_even_when_opposite()
        {
            Vector3[] directions = { Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitZ, new Vector3(1f, 2f, -3f), new Vector3(-1f, -2f, 3f), -Vector3.UnitY, new Vector3(0.95f, 0.1f, 0f), new Vector3(-0.95f, -0.1f, 0f) };
            foreach (Vector3 from in directions)
            {
                foreach (Vector3 to in directions)
                {
                    AssertVector(Vector3.Normalize(to), Vector3.Transform(Vector3.Normalize(from), RobotModel.FromTo(from, to)));
                }
            }
        }

        [Test]
        public void Parts_are_recorded_in_the_body_frame_and_meshes_around_their_pivot()
        {
            RobotModel model = Empty();
            Assert.AreEqual(0, model.Segment(SegmentKind.Root, -1, new Vector3(0f, 1f, 0f)));
            model.Box(PartRole.Chassis, new Vector3(0f, 1f, 0f), new Vector3(0.4f, 0.2f, 0.6f), Surface.Plate);
            Assert.AreEqual(1, model.Segment(SegmentKind.Leg, 0, new Vector3(0.5f, 1f, 0f), 3));
            model.Strut(PartRole.Leg, new Vector3(0.5f, 1f, 0f), new Vector3(0.5f, 0f, 0f), 0.1f, Surface.Metal);
            ModelPart leg = model.Parts[1];
            Assert.AreEqual(1, leg.Segment);
            Assert.AreEqual(PartRole.Leg, leg.Role);
            AssertVector(new Vector3(0.45f, 0f, -0.05f), leg.Min);
            AssertVector(new Vector3(0.55f, 1f, 0.05f), leg.Max);

            // Dans son segment, la patte est décrite autour du pivot (la hanche).
            var (min, max) = model.Segments[1].Mesh.Bounds(leg.FirstVertex);
            AssertVector(new Vector3(-0.05f, -1f, -0.05f), min);
            AssertVector(new Vector3(0.05f, 0f, 0.05f), max);

            model.Gem(PartRole.WeakPoint, new Vector3(0f, 1.5f, 0f), 0.1f, Surface.Glow);
            Assert.AreEqual(3, model.Parts.Count);
            ModelPart gem = model.Parts[2];
            Assert.AreEqual(1, gem.Segment, "un volume appartient au dernier segment ouvert");
            Assert.AreEqual(leg.FirstVertex + leg.VertexCount, gem.FirstVertex);
            Assert.AreEqual(8, gem.TriangleCount);
            Assert.AreEqual(12 + 12 + 8, model.TriangleCount);
            Assert.AreEqual(3, model.Segments[1].Index);
            Assert.AreEqual(0, model.Segments[1].Parent);
            AssertVector(new Vector3(0f, model.Config.WeakPointHeightMeters, 0f), model.WeakPoint);
        }

        [Test]
        public void A_prism_part_lies_where_it_is_turned()
        {
            RobotModel model = Empty();
            model.Segment(SegmentKind.Gun, -1, Vector3.Zero);
            model.Prism(PartRole.Weapon, new Vector3(0f, 1f, 0.5f), 0.02f, 0.02f, 1f, 6, Surface.Metal, RobotModel.FromTo(Vector3.UnitY, Vector3.UnitZ));
            ModelPart barrel = model.Parts.Single();
            Assert.AreEqual(1f, barrel.Size.Z, Tolerance);
            AssertVector(new Vector3(0f, 1f, 0.5f), barrel.Center);
        }

        [Test]
        public void The_raycast_finds_the_nearest_part_on_the_way_only()
        {
            RobotModel model = Empty();
            model.Segment(SegmentKind.Root, -1, Vector3.Zero);
            model.Box(PartRole.Housing, new Vector3(0f, 1f, 1f), new Vector3(0.2f, 0.2f, 0.2f), Surface.Metal);
            model.Gem(PartRole.WeakPoint, new Vector3(0f, 1f, 0f), 0.1f, Surface.Glow);
            Assert.AreEqual(PartRole.Housing, ModelRaycast.FirstHit(model, new Vector3(0f, 1f, 10f), new Vector3(0f, 1f, 0f))?.Role);
            Assert.AreEqual(PartRole.WeakPoint, ModelRaycast.FirstHit(model, new Vector3(0f, 1f, -10f), new Vector3(0f, 1f, 0f))?.Role);
            Assert.AreEqual(PartRole.WeakPoint, ModelRaycast.FirstHit(model, new Vector3(0.01f, 3f, 10f), new Vector3(0.01f, 1.05f, 0f))?.Role);
            Assert.IsNull(ModelRaycast.FirstHit(model, new Vector3(5f, 1f, 10f), new Vector3(5f, 1f, 0f)));
            Assert.AreEqual(float.PositiveInfinity, ModelRaycast.Intersect(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.One));
        }

        [Test]
        public void The_model_needs_its_settings()
        {
            Assert.Throws<ArgumentNullException>(() => new RobotModel(null));
        }
    }
}
