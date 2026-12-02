using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Propriété « non humanoïde » mesurable : la topologie tête-tronc-deux bras-deux jambes aux
    /// proportions humaines est absente. Le détecteur est d'abord éprouvé sur des figures témoins
    /// (un humain en pavés est reconnu, ses variantes non humaines ne le sont pas), puis appliqué
    /// aux quatre robots tels que le jeu les génère.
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
        private static List<(Vector3, Vector3)> Human(bool arms = true, bool legs = true, bool head = true)
        {
            var parts = new List<(Vector3, Vector3)> { Box(0f, 0.85f, 0f, 0.4f, 0.6f, 0.25f) };
            if (legs)
            {
                parts.Add(Box(-0.1f, 0f, 0f, 0.12f, 0.85f, 0.2f));
                parts.Add(Box(0.1f, 0f, 0f, 0.12f, 0.85f, 0.2f));
            }
            else
            {
                parts.Add(Box(0f, 0f, 0f, 0.4f, 0.85f, 0.3f));
            }

            if (arms)
            {
                parts.Add(Box(-0.27f, 0.8f, 0f, 0.1f, 0.65f, 0.1f));
                parts.Add(Box(0.27f, 0.8f, 0f, 0.1f, 0.65f, 0.1f));
            }

            if (head)
            {
                parts.Add(Box(0f, 1.45f, 0f, 0.1f, 0.08f, 0.1f));
                parts.Add(Box(0f, 1.53f, 0f, 0.2f, 0.22f, 0.22f));
            }

            return parts;
        }

        [Test]
        public void A_human_made_of_boxes_is_recognised()
        {
            SilhouetteReport report = Silhouette.Analyze(Human(), false);
            Assert.AreEqual(2, report.GroundPatches);
            Assert.AreEqual(1, report.LateralPairs);
            Assert.IsTrue(report.HasHead);
            Assert.That(report.Aspect, Is.InRange(2f, 6f));
            Assert.IsTrue(report.IsHumanoid);
        }

        [Test]
        public void A_human_with_arms_raised_forward_like_a_gunner_is_still_recognised()
        {
            List<(Vector3, Vector3)> parts = Human(arms: false);
            parts.Add(Box(-0.25f, 1.3f, 0.3f, 0.1f, 0.1f, 0.6f));
            parts.Add(Box(0.25f, 1.3f, 0.3f, 0.1f, 0.1f, 0.6f));
            Assert.IsTrue(Silhouette.Analyze(parts, false).IsHumanoid);
        }

        [Test]
        public void Each_missing_human_trait_is_enough_to_reject_the_figure()
        {
            Assert.IsFalse(Silhouette.Analyze(Human(arms: false), false).IsHumanoid, "sans bras");
            Assert.IsFalse(Silhouette.Analyze(Human(head: false), false).IsHumanoid, "sans tête");
            Assert.IsFalse(Silhouette.Analyze(Human(legs: false), false).IsHumanoid, "un seul appui");
            Assert.IsFalse(Silhouette.Analyze(Human(), true).IsHumanoid, "en vol");

            List<(Vector3, Vector3)> quadruped = Human();
            quadruped.Add(Box(-0.1f, 0f, 0.6f, 0.12f, 0.85f, 0.2f));
            quadruped.Add(Box(0.1f, 0f, 0.6f, 0.12f, 0.85f, 0.2f));
            Assert.AreEqual(4, Silhouette.Analyze(quadruped, false).GroundPatches);
            Assert.IsFalse(Silhouette.Analyze(quadruped, false).IsHumanoid, "quatre appuis");

            List<(Vector3, Vector3)> squat = Human().Select(p => (p.Item1 * new Vector3(4f, 1f, 1f), p.Item2 * new Vector3(4f, 1f, 1f))).ToList();
            Assert.Less(Silhouette.Analyze(squat, false).Aspect, 2f);
            Assert.IsFalse(Silhouette.Analyze(squat, false).IsHumanoid, "proportions d'engin, pas d'humain");
        }

        [Test]
        public void Nothing_to_measure_is_not_a_human()
        {
            Assert.IsFalse(Silhouette.Analyze(new List<(Vector3, Vector3)>(), false).IsHumanoid);
            Assert.Throws<ArgumentNullException>(() => Silhouette.Analyze((RobotModel)null));
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void No_robot_has_the_human_topology_and_none_stands_on_two_feet(RobotType type)
        {
            SilhouetteReport report = Silhouette.Analyze(RobotModelsTests.Model(type));
            TestContext.WriteLine($"{type} : appuis {report.GroundPatches}, paires latérales {report.LateralPairs}, tête {report.HasHead}, élancement {report.Aspect}");
            Assert.IsFalse(report.IsHumanoid);

            // Plus fort que la conjonction : aucun robot ne se tient sur deux appuis comme un bipède.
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
