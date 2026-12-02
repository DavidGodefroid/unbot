using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>
    /// <see cref="FrameGeometry"/> contre une transformation connue et non triviale : un quart de tour
    /// autour de Y puis une translation, du repère local vers celui de l'escouade. Les attendus sont
    /// calculés à la main, sans passer par une transformation et son inverse : une conversion faite
    /// dans le mauvais sens, ou oubliée, change les points.
    /// </summary>
    public sealed class FrameGeometryTests
    {
        // Local (x, y, z) → escouade (z + 2, y, -x - 1) : rotation de +90° autour de Y, puis (2, 0, -1).
        private static readonly QuarterTurnFrame Frame = new QuarterTurnFrame();

        [Test]
        public void The_quarter_turn_frame_of_these_tests_is_the_one_written_by_hand()
        {
            Assert.AreEqual(new Vector3(5f, 0.5f, -1f), Frame.LocalToSquad(new Vector3(0f, 0.5f, 3f)));
            Assert.AreEqual(new Vector3(0f, 0.5f, 3f), Frame.SquadToLocal(new Vector3(5f, 0.5f, -1f)));
        }

        [Test]
        public void Occupancy_and_walking_are_asked_at_the_local_point()
        {
            // Une boîte de 1 m centrée en (0, 0.5, 3) dans le repère LOCAL : en (5, 0.5, -1) dans celui de l'escouade.
            FakeWorldGeometry local = Box();
            var geometry = new FrameGeometry(local, Frame);
            Assert.IsTrue(geometry.IsOccupied(new Vector3(5f, 0.5f, -1f)));
            Assert.IsFalse(geometry.IsOccupied(new Vector3(0f, 0.5f, 3f)), "point local pris pour un point de l'escouade");
            Assert.IsFalse(geometry.IsWalkable(new Vector3(5f, 0f, -1f)), "sous la boîte");
            Assert.IsTrue(geometry.IsWalkable(new Vector3(0f, 0f, 3f)), "à l'escouade (0, 0, 3), le local est (-4, 0, -2) : libre");
            Assert.AreEqual(local.PlayableArea, geometry.PlayableArea);
            Assert.AreEqual(local.DetectedFloorArea, geometry.DetectedFloorArea);
            Assert.AreEqual(local.NavCellSize, geometry.NavCellSize);
        }

        [Test]
        public void A_line_of_sight_crosses_the_box_where_the_squad_sees_it()
        {
            var geometry = new FrameGeometry(Box(), Frame);
            Assert.IsFalse(geometry.IsLineClear(new Vector3(5f, 0.5f, -5f), new Vector3(5f, 0.5f, 3f)));
            Assert.IsTrue(geometry.IsLineClear(new Vector3(-3f, 0.5f, -1f), new Vector3(3f, 0.5f, -1f)), "s'arrête avant la boîte");
            Assert.IsTrue(geometry.IsLineClear(new Vector3(-4f, 0.5f, 3f), new Vector3(4f, 0.5f, 3f)), "passe où la boîte serait sans conversion");
        }

        [Test]
        public void A_ray_turns_with_the_frame_and_its_hit_comes_back_in_the_squad_frame()
        {
            var geometry = new FrameGeometry(Box(), Frame);

            // Escouade : de (5, 0.5, -5) vers +Z. Local : de (4, 0.5, 3) vers -X ; la face x = 0.5 est à 3.5 m.
            Assert.IsTrue(geometry.Raycast(new Vector3(5f, 0.5f, -5f), Vector3.UnitZ, 20f, out GeometryHit hit));
            Assert.AreEqual(3.5f, hit.Distance, 1e-4f);
            Assert.Less(Vector3.Distance(new Vector3(5f, 0.5f, -1.5f), hit.Point), 1e-4f);
            Assert.IsFalse(geometry.Raycast(new Vector3(5f, 0.5f, -5f), Vector3.UnitX, 20f, out _), "vers +X, l'escouade ne croise rien");
        }

        [Test]
        public void Spawn_and_cover_queries_go_out_local_and_their_points_come_back_in_the_squad_frame()
        {
            var local = new RecordingGeometry(new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 2f));
            var geometry = new FrameGeometry(local, Frame);
            var points = new List<Vector3>();

            int count = geometry.FindSpawnPoints(new SpawnQuery(new Vector3(2f, 0f, -1f), 1f, 4f, 0.3f, true, 5), points);
            Assert.AreEqual(2, count);
            Assert.AreEqual(Vector3.Zero, local.Spawn.Around, "l'origine de l'escouade est (0, 0, 0) en local");
            Assert.AreEqual((1f, 4f, 0.3f, true, 5), (local.Spawn.MinDistance, local.Spawn.MaxDistance, local.Spawn.ObstacleClearance, local.Spawn.PreferOutOfSight, local.Spawn.MaxResults));
            Assert.AreEqual(new Vector3(2f, 0f, -2f), points[0]);
            Assert.AreEqual(new Vector3(4f, 0f, -1f), points[1]);

            points.Clear();
            count = geometry.FindCoverPoints(new CoverQuery(new Vector3(2f, 0f, -1f), 3f, new Vector3(2f, 1f, 0f), 1.1f, 4), points);
            Assert.AreEqual(2, count);
            Assert.AreEqual(Vector3.Zero, local.Cover.Around);
            Assert.AreEqual(new Vector3(-1f, 1f, 0f), local.Cover.Threat, "menace (2, 1, 0) de l'escouade, (-1, 1, 0) en local");
            Assert.AreEqual((3f, 1.1f, 4), (local.Cover.Radius, local.Cover.ProbeHeight, local.Cover.MaxResults));
            Assert.AreEqual(new Vector3(2f, 0f, -2f), points[0]);
            Assert.AreEqual(new Vector3(4f, 0f, -1f), points[1]);
        }

        [Test]
        public void Seen_through_a_frame_and_back_the_yard_answers_like_itself()
        {
            FakeWorldGeometry squad = SquadYard.Build();
            var frame = new YawFrame(0.52f, new Vector3(2f, 0, -1f));

            // Le téléphone voit la cour dans son repère local ; FrameGeometry la remet dans celui de l'escouade.
            var local = new FrameGeometry(squad, frame.Inverse());
            var back = new FrameGeometry(local, frame);
            var standing = new Vector3(0, SquadYard.StandingEye, -3.2f);
            var crouched = new Vector3(0, SquadYard.CrouchedEye, -3.2f);
            var robot = new Vector3(0, 1.2f, 2f);
            Assert.IsTrue(back.IsLineClear(robot, standing));
            Assert.IsFalse(back.IsLineClear(robot, crouched), "le muret couvre le joueur accroupi");
            Assert.AreEqual(squad.IsWalkable(new Vector3(0, 0, 0)), back.IsWalkable(new Vector3(0, 0, 0)));
            Assert.AreEqual(squad.IsOccupied(new Vector3(0, 0.5f, -2.1f)), back.IsOccupied(new Vector3(0, 0.5f, -2.1f)));
            Assert.AreEqual(squad.PlayableArea, back.PlayableArea);

            Assert.IsTrue(back.Raycast(robot, Vector3.Normalize(crouched - robot), 20f, out GeometryHit hit));
            Assert.IsTrue(squad.Raycast(robot, Vector3.Normalize(crouched - robot), 20f, out GeometryHit expected));
            Assert.Less(Vector3.Distance(expected.Point, hit.Point), 1e-3f);

            var points = new List<Vector3>();
            var reference = new List<Vector3>();
            var query = new SpawnQuery(standing, 2f, 6f, 0.3f, false, 8);
            int count = back.FindSpawnPoints(query, points);
            Assert.AreEqual(squad.FindSpawnPoints(query, reference), count);
            Assert.Greater(count, 0);
            for (int i = 0; i < count; i++)
            {
                Assert.Less(Vector3.Distance(reference[i], points[i]), 1e-3f);
            }

            points.Clear();
            reference.Clear();
            var cover = new CoverQuery(standing, 4f, robot, 1f, 8);
            Assert.AreEqual(squad.FindCoverPoints(cover, reference), back.FindCoverPoints(cover, points));
            CollectionAssert.IsNotEmpty(points);
        }

        private static FakeWorldGeometry Box()
        {
            var local = new FakeWorldGeometry(-6f, -6f, 6f, 6f);
            local.AddBox(new Vector3(-0.5f, 0f, 2.5f), new Vector3(0.5f, 1f, 3.5f));
            return local;
        }

        /// <summary>Quart de tour écrit composante par composante, sans quaternion.</summary>
        private sealed class QuarterTurnFrame : IColocalizationProvider
        {
            public ColocalizationState State => ColocalizationState.Aligned;

            public Vector3 LocalToSquad(Vector3 p) => new Vector3(p.Z + 2f, p.Y, -p.X - 1f);

            public Vector3 SquadToLocal(Vector3 p) => new Vector3(-p.Z - 1f, p.Y, p.X - 2f);

            public Pose LocalToSquad(Pose pose) => throw new NotSupportedException("FrameGeometry ne convertit que des points");

            public Pose SquadToLocal(Pose pose) => throw new NotSupportedException("FrameGeometry ne convertit que des points");
        }

        /// <summary>Garde la dernière requête et rend deux points fixes, repère local.</summary>
        private sealed class RecordingGeometry : IWorldGeometry
        {
            private readonly Vector3[] _points;

            public RecordingGeometry(params Vector3[] points) => _points = points;

            public SpawnQuery Spawn { get; private set; }

            public CoverQuery Cover { get; private set; }

            public float PlayableArea => 0f;

            public float DetectedFloorArea => 0f;

            public float NavCellSize => 0.2f;

            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
            {
                hit = default;
                return false;
            }

            public bool IsLineClear(Vector3 a, Vector3 b) => true;

            public bool IsOccupied(Vector3 position) => false;

            public bool IsWalkable(Vector3 position) => true;

            public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
            {
                Spawn = query;
                return Add(results);
            }

            public int FindCoverPoints(in CoverQuery query, IList<Vector3> results)
            {
                Cover = query;
                return Add(results);
            }

            private int Add(IList<Vector3> results)
            {
                foreach (Vector3 point in _points)
                {
                    results.Add(point);
                }

                return _points.Length;
            }
        }
    }
}
