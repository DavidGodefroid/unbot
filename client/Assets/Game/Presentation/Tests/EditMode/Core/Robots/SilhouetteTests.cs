using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Filet « non humanoïde » : un buste humain (tronc, tête, un bras de chaque côté) est absent. Le
    /// détecteur est d'abord éprouvé sur des figures témoins (un humain en pavés et ses variantes
    /// trompeuses sont reconnus, les figures sans un trait humain ne le sont pas), puis appliqué aux
    /// quatre robots tels que le jeu les génère. La règle de la section 7 repose sur la revue humaine
    /// des captures ; ce test n'attrape que les régressions grossières.
    /// </summary>
    public sealed class SilhouetteTests
    {
        private static (Vector3, Vector3) Box(float x, float y, float z, float width, float height, float depth)
        {
            var half = new Vector3(width, height, depth) / 2f;
            var center = new Vector3(x, y + (height / 2f), z);
            return (center - half, center + half);
        }

        /// <summary>Humain debout en pavés, 1,75 m : jambes, tronc, bras le long du corps, cou, tête.</summary>
        private static List<(Vector3, Vector3)> Human(bool arms = true, bool legs = true, bool head = true, float headSize = 0.2f)
        {
            var parts = new List<(Vector3, Vector3)> { Box(0f, 0.85f, 0f, 0.4f, 0.6f, 0.25f) };
            if (legs)
            {
                parts.Add(Box(-0.1f, 0f, 0f, 0.12f, 0.85f, 0.2f));
                parts.Add(Box(0.1f, 0f, 0f, 0.12f, 0.85f, 0.2f));
            }

            if (arms)
            {
                parts.Add(Box(-0.27f, 0.8f, 0f, 0.1f, 0.65f, 0.1f));
                parts.Add(Box(0.27f, 0.8f, 0f, 0.1f, 0.65f, 0.1f));
            }

            if (head)
            {
                parts.Add(Box(0f, 1.45f, 0f, 0.1f, 0.08f, 0.1f));
                parts.Add(Box(0f, 1.53f, 0f, headSize, headSize + 0.02f, headSize + 0.02f));
            }

            return parts;
        }

        private static List<(Vector3, Vector3)> Without(List<(Vector3, Vector3)> parts, params int[] indices)
        {
            return parts.Where((_, i) => !indices.Contains(i)).ToList();
        }

        private static List<(Vector3, Vector3)> Moved(IEnumerable<(Vector3 Min, Vector3 Max)> parts, Vector3 by) => parts.Select(p => (p.Min + by, p.Max + by)).ToList();

        /// <summary>Boîtes englobantes des pavés tournés de <paramref name="degrees"/> autour de l'axe vertical de l'origine.</summary>
        private static List<(Vector3, Vector3)> Turned(IEnumerable<(Vector3 Min, Vector3 Max)> parts, float degrees)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f);
            return parts.Select(p =>
            {
                var corners = Enumerable.Range(0, 8).Select(c => Vector3.Transform(new Vector3((c & 1) == 0 ? p.Min.X : p.Max.X, (c & 2) == 0 ? p.Min.Y : p.Max.Y, (c & 4) == 0 ? p.Min.Z : p.Max.Z), turn)).ToList();
                return (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
            }).ToList();
        }

        /// <summary>Figures humaines, dont celles qui trompaient l'ancien détecteur (relecture de la pile #374 à #386).</summary>
        public static IEnumerable<TestCaseData> Humans()
        {
            yield return new TestCaseData(Human(), false).SetName("humain debout");

            List<(Vector3, Vector3)> gunner = Human(arms: false);
            gunner.Add(Box(-0.25f, 1.3f, 0.3f, 0.1f, 0.1f, 0.6f));
            gunner.Add(Box(0.25f, 1.3f, 0.3f, 0.1f, 0.1f, 0.6f));
            yield return new TestCaseData(gunner, false).SetName("bras tendus comme un tireur");

            List<(Vector3, Vector3)> jointed = Human(arms: false);
            jointed.AddRange(new[] { Box(-0.27f, 1.15f, 0f, 0.1f, 0.3f, 0.1f), Box(-0.27f, 1.1f, 0.05f, 0.08f, 0.08f, 0.35f) });
            jointed.AddRange(new[] { Box(0.27f, 1.15f, 0f, 0.1f, 0.3f, 0.1f), Box(0.27f, 0.85f, 0f, 0.08f, 0.32f, 0.08f) });
            yield return new TestCaseData(jointed, false).SetName("bras en deux segments");

            List<(Vector3, Vector3)> tpose = Human(arms: false);
            tpose.Add(Box(-0.55f, 1.33f, 0f, 0.7f, 0.1f, 0.1f));
            tpose.Add(Box(0.55f, 1.33f, 0f, 0.7f, 0.1f, 0.1f));
            yield return new TestCaseData(tpose, false).SetName("pose en T");

            List<(Vector3, Vector3)> oneOut = Human(arms: false);
            oneOut.Add(Box(-0.55f, 1.33f, 0f, 0.7f, 0.1f, 0.1f));
            oneOut.Add(Box(0.27f, 0.8f, 0f, 0.1f, 0.65f, 0.1f));
            yield return new TestCaseData(oneOut, false).SetName("un bras tendu, l'autre le long du corps");

            yield return new TestCaseData(Human(headSize: 0.32f), false).SetName("tête de 32 cm");
            yield return new TestCaseData(Turned(Human(), 30f), false).SetName("tourné de 30°");
            yield return new TestCaseData(Turned(Human(), 90f), false).SetName("tourné de 90°");
            yield return new TestCaseData(Moved(Human(), new Vector3(0.3f, 0f, -0.3f)), false).SetName("décalé de 0,3 m");

            List<(Vector3, Vector3)> pedestal = Moved(Human(), new Vector3(0f, 0.5f, 0f));
            pedestal.Add(Box(0f, 0f, 0f, 0.6f, 0.5f, 0.6f));
            yield return new TestCaseData(pedestal, false).SetName("sur un socle");

            List<(Vector3, Vector3)> tripod = Human(legs: false);
            for (int k = 0; k < 3; k++)
            {
                float a = k * 2f * MathF.PI / 3f;
                tripod.Add(Box(0.3f * MathF.Sin(a), 0f, 0.3f * MathF.Cos(a), 0.05f, 0.85f, 0.05f));
            }

            tripod.Add(Box(0f, 0.75f, 0f, 0.65f, 0.1f, 0.65f));
            yield return new TestCaseData(tripod, false).SetName("torse sur trépied");

            List<(Vector3, Vector3)> tracked = Human(legs: false);
            tracked.Add(Box(0f, 0f, 0f, 0.6f, 0.85f, 0.9f));
            yield return new TestCaseData(tracked, false).SetName("torse sur chenille");

            List<(Vector3, Vector3)> centaur = Moved(Without(Human(), 1, 2), new Vector3(0f, 0.15f, 0.45f));
            centaur.Add(Box(0f, 0.6f, 0f, 0.45f, 0.4f, 1.3f));
            foreach (var (x, z) in new[] { (-0.15f, 0.5f), (0.15f, 0.5f), (-0.15f, -0.5f), (0.15f, -0.5f) })
            {
                centaur.Add(Box(x, 0f, z, 0.1f, 0.6f, 0.1f));
            }

            yield return new TestCaseData(centaur, false).SetName("centaure");
            yield return new TestCaseData(Moved(Human(legs: false), new Vector3(0f, 1f, 0f)), true).SetName("humain volant, sans jambes");
        }

        [TestCaseSource(nameof(Humans))]
        public void Every_human_figure_is_recognised_whatever_it_stands_on_and_wherever_it_faces(List<(Vector3, Vector3)> figure, bool airborne)
        {
            SilhouetteReport report = Silhouette.Analyze(figure, airborne);
            TestContext.WriteLine($"tronc {report.HasTorso}, tête {report.HasHead}, bras {report.ArmSides}, vue {report.HeadingDegrees}°");
            Assert.IsTrue(report.IsHumanoid);
        }

        [Test]
        public void Each_missing_human_trait_is_enough_to_reject_the_figure()
        {
            Assert.IsFalse(Silhouette.Analyze(Human(arms: false), false).IsHumanoid, "sans bras");
            Assert.IsFalse(Silhouette.Analyze(Without(Human(), 3), false).IsHumanoid, "un seul bras");
            Assert.IsFalse(Silhouette.Analyze(Human(head: false), false).IsHumanoid, "sans tête");

            // Coupole plus large et plus profonde que le tronc : un dôme d'engin, pas une tête.
            List<(Vector3, Vector3)> dome = Human(head: false);
            dome.Add(Box(0f, 1.45f, 0f, 0.6f, 0.22f, 0.6f));
            Assert.IsFalse(Silhouette.Analyze(dome, false).IsHumanoid, "coupole");

            // Araignée à tête : les « bras » vont au sol, ce sont des pattes.
            List<(Vector3, Vector3)> spider = Human(arms: false, legs: false);
            spider.Add(Box(-0.5f, 1.33f, 0f, 0.6f, 0.08f, 0.08f));
            spider.Add(Box(-0.8f, 0f, 0f, 0.08f, 1.41f, 0.08f));
            spider.Add(Box(0.5f, 1.33f, 0f, 0.6f, 0.08f, 0.08f));
            spider.Add(Box(0.8f, 0f, 0f, 0.08f, 1.41f, 0.08f));
            Assert.IsFalse(Silhouette.Analyze(spider, false).IsHumanoid, "appendices posés au sol");

            // Une seule pièce en arceau au-dessus du tronc, des deux côtés : pas deux bras.
            List<(Vector3, Vector3)> yoke = Human(arms: false);
            yoke.Add(Box(-0.27f, 0.8f, 0f, 0.1f, 0.9f, 0.1f));
            yoke.Add(Box(0.27f, 0.8f, 0f, 0.1f, 0.9f, 0.1f));
            yoke.Add(Box(0f, 1.7f, 0f, 0.64f, 0.06f, 0.1f));
            Assert.AreEqual(1, Silhouette.Analyze(yoke, false).ArmSides, "arceau");
        }

        [Test]
        public void Supports_are_still_counted_but_no_longer_judged()
        {
            Assert.AreEqual(2, Silhouette.Analyze(Human(), false).GroundPatches);
            Assert.AreEqual(0, Silhouette.Analyze(Human(), true).GroundPatches);
            Assert.IsTrue(Silhouette.Analyze(Human(), true).IsHumanoid, "en vol, toujours humain");
        }

        [Test]
        public void Nothing_to_measure_is_not_a_human()
        {
            Assert.IsFalse(Silhouette.Analyze(new List<(Vector3, Vector3)>(), false).IsHumanoid);
            Assert.Throws<ArgumentNullException>(() => Silhouette.Analyze((RobotModel)null));
            Assert.Throws<ArgumentNullException>(() => Silhouette.Analyze(null, false));
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void No_robot_has_a_human_bust_and_none_stands_on_two_feet(RobotType type)
        {
            SilhouetteReport report = Silhouette.Analyze(RobotModelsTests.Model(type));
            TestContext.WriteLine($"{type} : appuis {report.GroundPatches}, tronc {report.HasTorso}, tête {report.HasHead}, bras {report.ArmSides}, vue {report.HeadingDegrees}°");
            Assert.IsFalse(report.IsHumanoid);

            // Aucun robot ne se tient sur deux appuis comme un bipède.
            Assert.AreNotEqual(2, report.GroundPatches);
        }

        [Test]
        public void The_four_silhouettes_differ_by_their_stance()
        {
            int[] patches = RobotModelsTests.Types.Select(t => Silhouette.Analyze(RobotModelsTests.Model(t)).GroundPatches).ToArray();
            CollectionAssert.AreEqual(new[] { 0, 4, 1, 3 }, patches, "vol, quatre pattes, chenille, trépied");
        }

        /// <summary>Lisible à 10 m : sur un écran portrait de 1080 px de large qui couvre 50° de champ
        /// horizontal (hypothèse de téléphone, à vérifier sur appareil), chaque robot occupe au moins
        /// 40 px dans chaque sens et son point faible au moins 10 px.</summary>
        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void Each_robot_and_its_weak_point_cover_enough_pixels_at_ten_metres(RobotType type)
        {
            RobotModel model = RobotModelsTests.Model(type);
            float pixelsPerMetre = 1080f / (2f * 10f * MathF.Tan(25f * MathF.PI / 180f));
            float width = model.Parts.Max(p => p.Max.X) - model.Parts.Min(p => p.Min.X);
            float height = model.Parts.Max(p => p.Max.Y) - model.Parts.Min(p => p.Min.Y);
            Assert.GreaterOrEqual(width * pixelsPerMetre, 40f);
            Assert.GreaterOrEqual(height * pixelsPerMetre, 40f);
            Assert.GreaterOrEqual(2f * model.Config.WeakPointRadiusMeters * pixelsPerMetre, 10f);
        }
    }
}
