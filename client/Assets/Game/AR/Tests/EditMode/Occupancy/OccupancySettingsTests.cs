using System;
using Game.AR.Occupancy;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Réglages de la grille d'occupation : valeurs de l'annexe E et domaine. Sans
    /// Unity : ces tests tournent aussi sous <c>dotnet test</c>.</summary>
    public sealed class OccupancySettingsTests
    {
        [Test]
        public void DefaultSettingsAreThoseOfAnnexE()
        {
            var s = new OccupancySettings();
            Assert.AreEqual(0.1f, s.VoxelSize);
            Assert.AreEqual(16, s.BlockSize);
            Assert.AreEqual(8, s.CounterMax);
            Assert.AreEqual(3, s.FullThreshold);
            Assert.AreEqual(15f, s.KeepRadius);
            Assert.AreEqual(0.2f, s.LineEndMargin);
            Assert.AreEqual(80, s.SampleColumns);
            Assert.AreEqual(60, s.SampleRows);
            Assert.AreEqual(0.3f, s.MinDepth);
            Assert.AreEqual(8f, s.MaxDepth);
            Assert.AreEqual(DepthConfidence.Medium, s.MinConfidence);
            Assert.AreEqual(0.1f, s.CarveStep);
            Assert.AreEqual(0.15f, s.CarveStopBeforeHit);
        }

        [Test]
        public void DefaultRuleIsSurfaceAwareAndTheLiteralReadingStaysAvailable()
        {
            // ADR 0003, point 11 : la lecture littérale des étapes 5 et 6 vide les murs vus en
            // incidence rasante. Elle reste disponible par le réglage.
            var s = new OccupancySettings();
            Assert.AreEqual(IntegrationRule.SurfaceAware, s.Rule);
            Assert.AreEqual(0.02f, s.HitInset);
            Assert.AreEqual(IntegrationRule.Literal, new OccupancySettings { Rule = IntegrationRule.Literal }.ValidatedCopy().Rule);
            Assert.AreEqual(IntegrationRule.HitProtects, new OccupancySettings { Rule = IntegrationRule.HitProtects }.ValidatedCopy().Rule);
        }

        [Test]
        public void SettingsOutOfDomainAreRejected()
        {
            Assert.Throws<ArgumentException>(() => new OccupancySettings { BlockSize = 12 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { VoxelSize = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { FullThreshold = 9 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CounterMax = 256 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MaxDepth = 0.2f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { SampleRows = 0 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { Rule = (IntegrationRule)3 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { HitInset = -0.01f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { DepthFrameStep = 0 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { DepthFrameStep = 3 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { HitInset = 0.1f }.ValidatedCopy(), "un voxel entier");
            Assert.AreEqual(0f, new OccupancySettings { HitInset = 0f }.ValidatedCopy().HitInset);
        }

        [Test]
        public void SurfaceAwareThresholdsAreSettingsWithTheirFormerValues()
        {
            OccupancySettings s = new OccupancySettings().ValidatedCopy();
            Assert.AreEqual(0.03f, s.SameSurfaceTolerance);
            Assert.AreEqual(2f, s.JumpRatio);
            Assert.AreEqual(1f, s.MinJumpInVoxels);
            Assert.AreEqual(4, s.NoisyHitRatio);

            var tuned = new OccupancySettings { SameSurfaceTolerance = 0f, JumpRatio = 1f, MinJumpInVoxels = 0.5f, NoisyHitRatio = 1 }.ValidatedCopy();
            Assert.AreEqual(0f, tuned.SameSurfaceTolerance);
            Assert.AreEqual(1f, tuned.JumpRatio);
            Assert.AreEqual(0.5f, tuned.MinJumpInVoxels);
            Assert.AreEqual(1, tuned.NoisyHitRatio);
            Assert.AreEqual(65536, new OccupancySettings { NoisyHitRatio = 65536 }.ValidatedCopy().NoisyHitRatio);

            Assert.Throws<ArgumentException>(() => new OccupancySettings { SameSurfaceTolerance = -0.01f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { SameSurfaceTolerance = float.NaN }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { SameSurfaceTolerance = float.PositiveInfinity }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { JumpRatio = 0.99f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { JumpRatio = float.NaN }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MinJumpInVoxels = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MinJumpInVoxels = float.PositiveInfinity }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { NoisyHitRatio = 0 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { NoisyHitRatio = 65537 }.ValidatedCopy(), "débordement de hits × rapport");
        }

        [Test]
        public void NonFiniteValuesAreRejected()
        {
            float nan = float.NaN;
            float inf = float.PositiveInfinity;
            Assert.Throws<ArgumentException>(() => new OccupancySettings { VoxelSize = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { VoxelSize = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { KeepRadius = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { KeepRadius = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { LineEndMargin = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { LineEndMargin = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MinDepth = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MaxDepth = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MaxDepth = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStep = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStep = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStopBeforeHit = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStopBeforeHit = nan }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { HitInset = inf }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { HitInset = nan }.ValidatedCopy());
        }

        [Test]
        public void CarveStepMustBeAtLeastAQuarterOfAVoxel()
        {
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStep = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStep = 1e-6f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CarveStep = 0.024f }.ValidatedCopy());
            Assert.AreEqual(0.025f, new OccupancySettings { CarveStep = 0.025f }.ValidatedCopy().CarveStep);
            Assert.Throws<ArgumentException>(() => new OccupancySettings { VoxelSize = 0.5f }.ValidatedCopy(), "0,1 < 0,5 / 4");
        }

        [Test]
        public void ValidatedCopyIsIndependentOfTheOriginal()
        {
            var settings = new OccupancySettings { VoxelSize = 0.05f, BlockSize = 8 };
            OccupancySettings copy = settings.ValidatedCopy();
            settings.VoxelSize = 0.2f;
            Assert.AreEqual(0.05f, copy.VoxelSize);
            Assert.AreEqual(8, copy.BlockSize);
        }
    }
}
