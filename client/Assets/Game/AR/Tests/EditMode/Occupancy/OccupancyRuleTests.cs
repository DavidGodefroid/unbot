using System;
using System.Numerics;
using Game.AR.Occupancy;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>
    /// Les trois règles d'intégration (<see cref="IntegrationRule"/>), sur des compteurs posés à
    /// la main et sur des images de plans calculées exactement, sans bruit. Les scènes complètes
    /// sont dans <see cref="OccupancyMotionTests"/> et dans les tests de conformité du monde.
    /// </summary>
    public sealed class OccupancyRuleTests
    {
        const int Columns = 80;
        const int Rows = 60;
        const float Focal = 66.25f;
        const float Voxel = 0.1f;

        static readonly Vector3 Here = new Vector3(0.25f, 1.25f, 0.35f);
        static readonly Pose Camera = new Pose(new Vector3(0.05f, 1.55f, 0.05f), Quaternion.Identity);

        static OccupancyGrid Grid(IntegrationRule rule)
        {
            return new OccupancyGrid(new OccupancySettings { Rule = rule });
        }

        /// <summary>Compteur à 4, puis une image où le voxel est touché une fois et traversé trois fois.</summary>
        static int CountAfterOneHitAndThreeCrossings(IntegrationRule rule, bool hitFirst)
        {
            OccupancyGrid grid = Grid(rule);
            for (int n = 0; n < 4; n++)
            {
                grid.MarkHit(Here);
            }

            grid.Commit(Vector3.Zero);
            if (hitFirst)
            {
                grid.MarkHit(Here);
            }

            for (int n = 0; n < 3; n++)
            {
                grid.MarkFree(Here);
            }

            if (!hitFirst)
            {
                grid.MarkHit(Here);
            }

            grid.Commit(Vector3.Zero);
            return grid.GetCount(Here);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void VoxelHitInAnImageIgnoresTheRaysThatCrossItInThatImage(bool hitFirst)
        {
            Assert.AreEqual(2, CountAfterOneHitAndThreeCrossings(IntegrationRule.Literal, hitFirst), "à la lettre : 4 + 1 - 3");
            Assert.AreEqual(5, CountAfterOneHitAndThreeCrossings(IntegrationRule.HitProtects, hitFirst), "touché : 4 + 1");
            Assert.AreEqual(5, CountAfterOneHitAndThreeCrossings(IntegrationRule.SurfaceAware, hitFirst));
        }

        [TestCase(IntegrationRule.Literal)]
        [TestCase(IntegrationRule.HitProtects)]
        [TestCase(IntegrationRule.SurfaceAware)]
        public void VoxelThatIsNotHitLosesOnePerRayThatCrossesIt(IntegrationRule rule)
        {
            // Plusieurs -1 par image : c'est ce qui vide un obstacle parti en deux ou trois images.
            OccupancyGrid grid = Grid(rule);
            for (int n = 0; n < 8; n++)
            {
                grid.MarkHit(Here);
            }

            grid.Commit(Vector3.Zero);
            for (int n = 0; n < 6; n++)
            {
                grid.MarkFree(Here);
            }

            grid.Commit(Vector3.Zero);
            Assert.AreEqual(2, grid.GetCount(Here));

            // La protection ne dure que l'image du touché : l'image suivante le vide.
            grid.MarkHit(Here);
            grid.MarkFree(Here);
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(rule == IntegrationRule.Literal ? 2 : 3, grid.GetCount(Here));
            grid.MarkFree(Here);
            grid.MarkFree(Here);
            grid.MarkFree(Here);
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(0, grid.GetCount(Here));
        }

        /// <summary>Image 80 × 60 d'un plan vu par <see cref="Camera"/> : le plan passe par
        /// <paramref name="point"/> et a pour normale <paramref name="normal"/>.</summary>
        static DepthFrame PlaneFrame(Vector3 point, Vector3 normal)
        {
            var depth = new float[Columns * Rows];
            float offset = Vector3.Dot(normal, point - Camera.Position);
            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    var ray = new Vector3((u + 0.5f - (Columns / 2f)) / Focal, -(v + 0.5f - (Rows / 2f)) / Focal, 1f);
                    float along = Vector3.Dot(normal, ray);
                    float d = MathF.Abs(along) > 1e-6f ? offset / along : 0f;
                    depth[(v * Columns) + u] = d > 0f ? d : 0f;
                }
            }

            return new DepthFrame(depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, Camera);
        }

        /// <summary>Mur de gauche d'un couloir, parallèle à l'axe optique, dont la face est en
        /// x = -0,57 : il ne mord que de 3 cm sur la couche de voxels [-0,6 ; -0,5[. La couche est
        /// d'abord remplie à 8 de z = 1 à 7 m sur la rangée de la caméra, puis une image du mur
        /// est intégrée. Renvoie le nombre de ces 60 voxels dont le compteur a baissé.</summary>
        static int WallVoxelsErodedByOneGrazingImage(IntegrationRule rule)
        {
            OccupancyGrid grid = Grid(rule);
            for (int k = 10; k < 70; k++)
            {
                for (int n = 0; n < 8; n++)
                {
                    grid.MarkHit(new Vector3(-0.55f, 1.55f, (k + 0.5f) * Voxel));
                }
            }

            grid.Commit(Vector3.Zero);
            grid.Integrate(PlaneFrame(new Vector3(-0.57f, 0f, 0f), Vector3.UnitX));
            int eroded = 0;
            for (int k = 10; k < 70; k++)
            {
                eroded += grid.GetCount(new Vector3(-0.55f, 1.55f, (k + 0.5f) * Voxel)) < 8 ? 1 : 0;
            }

            return eroded;
        }

        [Test]
        public void RaysThatHitAWallFurtherAlongDoNotEmptyTheVoxelsOfThatWall()
        {
            // Mesuré : 22 voxels entamés sur 60 à la lettre, et autant quand le touché protège :
            // ce sont ceux qu'aucun échantillon de l'image ne touche, entre deux colonnes
            // d'échantillons. Aucun quand la marge d'arrêt est comptée depuis le plan du mur.
            int literal = WallVoxelsErodedByOneGrazingImage(IntegrationRule.Literal);
            int hitProtects = WallVoxelsErodedByOneGrazingImage(IntegrationRule.HitProtects);
            Console.WriteLine($"voxels du mur entamés par une image rasante : {literal} à la lettre, {hitProtects} avec le touché qui protège");
            Assert.That(literal, Is.GreaterThanOrEqualTo(15), "l'érosion rasante de la lecture littérale");
            Assert.That(hitProtects, Is.GreaterThanOrEqualTo(15), "le touché ne protège pas un voxel que l'image ne touche pas");
            Assert.AreEqual(0, WallVoxelsErodedByOneGrazingImage(IntegrationRule.SurfaceAware));
        }

        [Test]
        public void RayThatCrossesAVoxelHitByAnotherRayOfTheImageDoesNotEmptyIt()
        {
            // Deux pixels à 1 mm d'écart : le premier touche le voxel à 2 m, le second le
            // traverse pour toucher à 3 m. Sans voisin assez loin pour estimer une surface, la
            // règle SurfaceAware se réduit ici à HitProtects.
            var frame = new DepthFrame(new[] { 2f, 3f }, null, 2, 1, 1000f, 1000f, 1f, 0.5f, Camera);
            Vector3 hit = Camera.Position + new Vector3(0f, 0f, 2f);
            foreach (IntegrationRule rule in new[] { IntegrationRule.Literal, IntegrationRule.HitProtects, IntegrationRule.SurfaceAware })
            {
                OccupancyGrid grid = Grid(rule);
                grid.Integrate(frame);
                Assert.AreEqual(rule == IntegrationRule.Literal ? 0 : 1, grid.GetCount(hit), rule.ToString());
                Assert.AreEqual(1, grid.GetCount(Camera.Position + new Vector3(0f, 0f, 3f)), rule.ToString());
            }
        }

        [Test]
        public void SurfaceSeenFromTheFrontIsStillCarvedUpToFifteenCentimetres()
        {
            // Mur de face à 2 m de la caméra (z = 2,05). De face, le plan du mur et la mesure
            // sont à la même distance : rien ne change par rapport à la lecture littérale.
            foreach (IntegrationRule rule in new[] { IntegrationRule.Literal, IntegrationRule.SurfaceAware })
            {
                OccupancyGrid grid = Grid(rule);
                var before = new Vector3(0.05f, 1.55f, 1.85f);
                var inMargin = new Vector3(0.05f, 1.55f, 1.95f);
                for (int n = 0; n < 8; n++)
                {
                    grid.MarkHit(before);
                    grid.MarkHit(inMargin);
                }

                grid.Commit(Vector3.Zero);
                grid.Integrate(PlaneFrame(new Vector3(0f, 0f, 2.05f), Vector3.UnitZ));
                Assert.AreEqual(0, grid.GetCount(before), rule + " : à 20 cm du mur, vidé");
                Assert.AreEqual(8, grid.GetCount(inMargin), rule + " : dans la marge de 15 cm, intact");
                Assert.Greater(grid.GetCount(new Vector3(0.05f, 1.55f, 2.05f)), 0, rule + " : voxel du mur");
            }
        }

        /// <summary>Mesures reçues par les deux couches de voxels de part et d'autre de z = 2 m,
        /// pour un mur de face dont la face est 5 mm devant cette limite.</summary>
        static void HitsAroundTheBoundary(IntegrationRule rule, float inset, out int inFront, out int behind)
        {
            var grid = new OccupancyGrid(new OccupancySettings { Rule = rule, HitInset = inset, CounterMax = 255 });
            grid.Integrate(PlaneFrame(new Vector3(0f, 0f, 1.995f), Vector3.UnitZ));
            inFront = 0;
            behind = 0;
            for (float x = -1.95f; x < 2f; x += Voxel)
            {
                for (float y = 0.05f; y < 3f; y += Voxel)
                {
                    inFront += grid.GetCount(new Vector3(x, y, 1.95f));
                    behind += grid.GetCount(new Vector3(x, y, 2.05f));
                }
            }
        }

        [Test]
        public void MeasureIsPushedIntoTheSurfaceBeforeChoosingItsVoxel()
        {
            // La matière est derrière la face : enfoncée de 2 cm, la mesure tombe dans le voxel
            // du mur et plus dans le voxel libre devant lui.
            HitsAroundTheBoundary(IntegrationRule.SurfaceAware, 0.02f, out int inFront, out int behind);
            Assert.AreEqual(0, inFront);
            Assert.AreEqual(Columns * Rows, behind);

            HitsAroundTheBoundary(IntegrationRule.SurfaceAware, 0f, out inFront, out behind);
            Assert.AreEqual(Columns * Rows, inFront, "sans enfoncement");
            Assert.AreEqual(0, behind);

            HitsAroundTheBoundary(IntegrationRule.HitProtects, 0.02f, out inFront, out behind);
            Assert.AreEqual(Columns * Rows, inFront, "l'enfoncement n'appartient qu'à la règle SurfaceAware");
            Assert.AreEqual(0, behind);
        }

        [Test]
        public void MeasureWithoutNeighbourFollowsTheRuleWithoutCorrection()
        {
            // Un seul pixel : pas d'orientation estimable, donc ni enfoncement ni marge allongée.
            var grid = new OccupancyGrid();
            var pixel = new DepthFrame(new[] { 1.945f }, null, 1, 1, 1f, 1f, 0.5f, 0.5f, Camera);
            grid.Integrate(pixel);
            Assert.AreEqual(1, grid.GetCount(Camera.Position + new Vector3(0f, 0f, 1.945f)));
            Assert.AreEqual(0, grid.GetCount(Camera.Position + new Vector3(0f, 0f, 2f)));
        }
    }
}
