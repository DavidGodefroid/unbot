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
        public void SettingsOutOfDomainAreRejected()
        {
            Assert.Throws<ArgumentException>(() => new OccupancySettings { BlockSize = 12 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { VoxelSize = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { FullThreshold = 9 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { CounterMax = 256 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { MaxDepth = 0.2f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new OccupancySettings { SampleRows = 0 }.ValidatedCopy());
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
