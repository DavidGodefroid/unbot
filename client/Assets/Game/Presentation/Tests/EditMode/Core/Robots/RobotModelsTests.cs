using System;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotModelsTests
    {
        private const float Tolerance = 1e-4f;

        public static readonly RobotType[] Types = { RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman };

        internal static RobotModel Model(RobotType type, BalanceConfig balance = null) => RobotModels.Build((balance ?? SimRig.Balance).Robots[type]);

        [TestCaseSource(nameof(Types))]
        public void Each_model_fits_its_triangle_budget(RobotType type)
        {
            RobotModel model = Model(type);
            Assert.LessOrEqual(model.TriangleCount, RobotBudget.MaxRobotTriangles);
            Assert.AreEqual(model.TriangleCount, model.Parts.Sum(p => p.TriangleCount));
            TestContext.WriteLine($"{type} : {model.TriangleCount} triangles, {model.Segments.Count} segments");
        }

        [Test]
        public void Twelve_robots_with_their_effects_leave_half_of_the_scene_budget_to_the_decor()
        {
            int robots = SimRig.Balance.Safety.MaxRobotsOnScreen;
            int worst = Types.Max(t => Model(t).TriangleCount);
            Assert.LessOrEqual(worst, RobotBudget.MaxRobotTriangles);
            Assert.LessOrEqual((robots * (RobotBudget.MaxRobotTriangles + RobotBudget.MaxEffectTriangles)) + RobotBudget.DecorReserveTriangles, RobotBudget.SceneTriangles);
        }

        [TestCaseSource(nameof(Types))]
        public void Segments_form_a_tree_rooted_on_the_body(RobotType type)
        {
            RobotModel model = Model(type);
            Assert.AreEqual(SegmentKind.Root, model.Segments[0].Kind);
            Assert.AreEqual(-1, model.Segments[0].Parent);
            for (int i = 1; i < model.Segments.Count; i++)
            {
                Assert.AreNotEqual(SegmentKind.Root, model.Segments[i].Kind);
                Assert.That(model.Segments[i].Parent, Is.InRange(0, i - 1));
            }

            Assert.AreEqual(1, model.Segments.Count(s => s.Kind == SegmentKind.Gun), "un canon, qui recule au tir");
        }

        [TestCaseSource(nameof(Types))]
        public void Every_face_points_outward_of_its_volume(RobotType type)
        {
            RobotModel model = Model(type);
            foreach (ModelPart part in model.Parts)
            {
                MeshBuilder mesh = model.Segments[part.Segment].Mesh;
                Assert.AreEqual(0, part.VertexCount % 3);
                Vector3 inside = part.Center - model.Segments[part.Segment].Pivot;
                for (int v = part.FirstVertex; v < part.FirstVertex + part.VertexCount; v += 3)
                {
                    Vector3 normal = Vector3.Cross(mesh.Positions[v + 1] - mesh.Positions[v], mesh.Positions[v + 2] - mesh.Positions[v]);
                    Assert.Greater(Vector3.Dot(normal, ((mesh.Positions[v] + mesh.Positions[v + 1] + mesh.Positions[v + 2]) / 3f) - inside), 0f, $"{type} {part.Role}");
                }
            }
        }

        [TestCaseSource(nameof(Types))]
        public void The_glowing_weak_point_sits_exactly_on_the_core_hit_sphere(RobotType type)
        {
            RobotConfig config = SimRig.Balance.Robots[type];
            RobotModel model = Model(type);
            ModelPart core = model.Parts.Single(p => p.Role == PartRole.WeakPoint);
            Assert.AreEqual(Surface.Weak, core.Surface);

            // Même point que Game.Core : position du robot + décalage de la base + hauteur du point faible.
            Vector3 position = new Vector3(2f, config.Flies ? 1.8f : 0f, -3f);
            Vector3 expected = RobotBody.WeakPointOf(config, position) - RobotBody.BaseOf(config, position);
            Assert.AreEqual(0f, Vector3.Distance(expected, core.Center), Tolerance);
            Assert.AreEqual(0f, Vector3.Distance(expected, model.WeakPoint), Tolerance);
            float diameter = 2f * config.WeakPointRadiusMeters;
            Assert.AreEqual(diameter, core.Size.X, Tolerance);
            Assert.AreEqual(diameter, core.Size.Y, Tolerance);
            Assert.AreEqual(diameter, core.Size.Z, Tolerance);
        }

        [TestCaseSource(nameof(Types))]
        public void The_weak_point_can_be_seen_from_ten_metres_in_front_and_thirty_degrees_aside(RobotType type)
        {
            RobotModel model = Model(type);
            float r = model.Config.WeakPointRadiusMeters;
            Vector3 core = model.WeakPoint + new Vector3(0.05f * r, 0f, 0f); // hors des arêtes de la gemme
            Vector3[] targets = { core, core + new Vector3(0f, 0.6f * r, 0f), core - new Vector3(0f, 0.6f * r, 0f), core + new Vector3(0.6f * r, 0f, 0f), core - new Vector3(0.6f * r, 0f, 0f) };
            foreach (float yaw in new[] { 0f, -MathF.PI / 6f, MathF.PI / 6f })
            {
                Vector3 eye = core + new Vector3(10f * MathF.Sin(yaw), 0f, 10f * MathF.Cos(yaw));
                bool seen = targets.Any(t => ModelRaycast.FirstHit(model, eye, t)?.Role == PartRole.WeakPoint);
                Assert.IsTrue(seen, $"{type} : point faible caché vu sous {yaw} rad");
            }
        }

        /// <summary>Ce qui dépasse du cylindre touchable de <c>Game.Core</c> (rayon r) ne se touche pas :
        /// seuls pieds, chenille et rotors en sortent, jusqu'à 1,5 r, et les canons, celui du Tireur
        /// d'élite (signe distinctif, raccourci à 0,4 de la hauteur) jusqu'à 2,7 r ; le reste du corps
        /// y tient à 15 % près. Mesuré sommet par sommet.</summary>
        [TestCaseSource(nameof(Types))]
        public void What_sticks_out_of_the_hit_cylinder_is_feet_guns_and_tracks_and_stays_close(RobotType type)
        {
            RobotModel model = Model(type);
            float r = model.Config.BodyRadiusMeters, worst = 0f;
            foreach (ModelPart part in model.Parts)
            {
                MeshBuilder mesh = model.Segments[part.Segment].Mesh;
                float reach = Enumerable.Range(part.FirstVertex, part.VertexCount).Select(v => mesh.Positions[v] + model.Segments[part.Segment].Pivot).Max(p => new Vector2(p.X, p.Z).Length()) / r;
                bool allowed = part.Role == PartRole.Leg || part.Role == PartRole.Track || part.Role == PartRole.Rotor;
                Assert.LessOrEqual(reach, part.Role == PartRole.Weapon ? 2.7f : allowed ? 1.5f : 1.15f, $"{type} {part.Role}");
                worst = MathF.Max(worst, reach);
            }

            TestContext.WriteLine($"{type} : dépasse jusqu'à {worst:0.00} r");
        }

        [Test]
        public void The_marksman_head_is_a_sensor_rig_much_wider_than_a_human_head()
        {
            RobotModel model = Model(RobotType.Marksman);
            ModelPart[] head = model.Parts.Where(p => p.Min.Y >= model.Config.MuzzleHeightMeters + 0.02f).ToArray();
            float width = head.Max(p => p.Max.X) - head.Min(p => p.Min.X);
            Assert.Greater(width, 0.45f, "tête de capteurs de plus de 45 cm");
            Assert.GreaterOrEqual(head.Count(p => p.Role == PartRole.Housing), 4, "plateau, boîtiers, parabole, lunette, antenne");
        }

        [TestCaseSource(nameof(Types))]
        public void Only_eyes_and_the_weak_point_glow_and_the_body_is_dark_metal(RobotType type)
        {
            RobotModel model = Model(type);
            Assert.IsTrue(model.Parts.Any(p => p.Role == PartRole.Eye), "yeux");
            foreach (ModelPart part in model.Parts)
            {
                // Deux lumières séparées : un impact ne fait briller que la gemme, pas les yeux.
                Assert.AreEqual(part.Role == PartRole.Eye, part.Surface == Surface.Glow, part.Role.ToString());
                Assert.AreEqual(part.Role == PartRole.WeakPoint, part.Surface == Surface.Weak, part.Role.ToString());
            }

            int glow = model.Parts.Where(p => p.Surface == Surface.Glow || p.Surface == Surface.Weak).Sum(p => p.TriangleCount);
            Assert.Less(glow, model.TriangleCount / 4, "le métal domine");
        }

        [TestCaseSource(nameof(Types))]
        public void The_model_fills_the_body_height_stands_on_the_ground_and_fires_from_the_muzzle(RobotType type)
        {
            RobotModel model = Model(type);
            RobotConfig config = model.Config;
            float top = model.Parts.Max(p => p.Max.Y);
            float bottom = model.Parts.Min(p => p.Min.Y);
            Assert.That(top, Is.InRange(0.97f * config.BodyHeightMeters, 1.05f * config.BodyHeightMeters));
            Assert.That(bottom, Is.InRange(-Tolerance, config.Flies ? 0.5f * config.BodyHeightMeters : Tolerance));
            Assert.AreEqual(0f, model.MuzzleTip.X, Tolerance);
            Assert.AreEqual(config.MuzzleHeightMeters, model.MuzzleTip.Y, Tolerance);
            float front = model.Parts.Where(p => p.Role == PartRole.Weapon).Max(p => p.Max.Z);
            Assert.AreEqual(front, model.MuzzleTip.Z, 0.05f, "l'éclair part du bout du canon");
            Assert.That(model.HipHeight, Is.InRange(0.1f, config.BodyHeightMeters));
        }

        [Test]
        public void Models_follow_other_balance_values()
        {
            BalanceConfig bigger = SimRig.LoadBalance((file, text) => file != "robots.json" ? text
                : text.Replace("\"radius_m\": 0.35", "\"radius_m\": 0.5", StringComparison.Ordinal)
                    .Replace("\"height_m\": 1.7", "\"height_m\": 2.2", StringComparison.Ordinal)
                    .Replace("\"height_m\": 1.55", "\"height_m\": 1.9", StringComparison.Ordinal));
            foreach (RobotType type in Types)
            {
                RobotModel model = Model(type, bigger);
                Assert.AreEqual(bigger.Robots[type].WeakPointHeightMeters, model.Parts.Single(p => p.Role == PartRole.WeakPoint).Center.Y, Tolerance);
                Assert.LessOrEqual(model.Parts.Max(p => p.Max.Y), 1.05f * bigger.Robots[type].BodyHeightMeters);
                Assert.LessOrEqual(model.TriangleCount, RobotBudget.MaxRobotTriangles);
            }

            Assert.AreEqual(2.2f, bigger.Robots[RobotType.Soldier].BodyHeightMeters, Tolerance, "le remplacement a bien eu lieu");
        }
    }
}
