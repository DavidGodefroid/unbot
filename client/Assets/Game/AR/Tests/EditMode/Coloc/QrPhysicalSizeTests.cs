using System;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Taille physique du code et table des appareils (annexe E).</summary>
    public sealed class QrPhysicalSizeTests
    {
        [Test]
        public void SideInPixelsDividedByTheDensityGivesMetres()
        {
            // 460 points par pouce, 920 pixels : 2 pouces, soit 5,08 cm.
            Assert.IsTrue(QrPhysicalSize.TryMetres(920, 460f, out float metres));
            Assert.AreEqual(0.0508f, metres, 1e-6f);
        }

        [TestCase(0f)]
        [TestCase(-326f)]
        [TestCase(72f)]
        [TestCase(99.9f)]
        [TestCase(1000.1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void UnknownOrAberrantDensityIsRefused(float dpi)
        {
            Assert.IsFalse(QrPhysicalSize.TryMetres(800, dpi, out float metres));
            Assert.AreEqual(0f, metres);
        }

        [Test]
        public void EmptyCodeIsRefused()
        {
            Assert.IsFalse(QrPhysicalSize.TryMetres(0, 326f, out _));
            Assert.IsTrue(QrPhysicalSize.TryMetres(1, 100f, out _));
            Assert.IsTrue(QrPhysicalSize.TryMetres(1, 1000f, out _));
        }

        [Test]
        public void ModulesKeepAnIntegerNumberOfPixels()
        {
            // Écran de 1170 pixels de large, code de 37 modules plus 8 de zone blanche, 90 % :
            // 1053 / 45 = 23,4, donc 23 pixels par module, 1035 pixels de côté.
            Assert.AreEqual(23, QrPhysicalSize.PixelsPerModule(1170, 45, 0.9f));
            Assert.AreEqual(0, QrPhysicalSize.PixelsPerModule(40, 45, 1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => QrPhysicalSize.PixelsPerModule(1170, 45, 0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => QrPhysicalSize.PixelsPerModule(1170, 0, 0.9f));
            Assert.Throws<ArgumentOutOfRangeException>(() => QrPhysicalSize.PixelsPerModule(1170, 45, 1.1f));
        }

        [Test]
        public void TableCorrectsKnownModelsAndFallsBackToTheGenericValue()
        {
            var table = new DeviceOffsetTable();
            var known = new DeviceOffset(new Vector3(0.015f, -0.052f, -0.0078f), 460f);
            table.Add("Phone1,1", known);
            table.Add("Phone2,1", new DeviceOffset(new Vector3(0f, -0.07f, -0.009f), 0f));
            Assert.AreEqual(2, table.Count);

            Assert.AreEqual(known.CameraToScreenCenter, table.CameraToScreenCenter("Phone1,1"));
            Assert.AreEqual(460f, table.Dpi("Phone1,1", 72f));
            Assert.AreEqual(401f, table.Dpi("Phone2,1", 401f), "sans densité dans la table, celle du système");
            Assert.AreEqual(DeviceOffsetTable.Generic.CameraToScreenCenter, table.CameraToScreenCenter("Unknown"));
            Assert.AreEqual(DeviceOffsetTable.Generic.CameraToScreenCenter, table.CameraToScreenCenter(null));
            Assert.AreEqual(326f, table.Dpi("Unknown", 326f));
        }

        [Test]
        public void TableRefusesAberrantEntries()
        {
            var table = new DeviceOffsetTable();
            Assert.Throws<ArgumentException>(() => table.Add(" ", DeviceOffsetTable.Generic));
            Assert.Throws<ArgumentException>(() => table.Add("A", new DeviceOffset(new Vector3(0f, -0.5f, 0f), 0f)));
            Assert.Throws<ArgumentException>(() => table.Add("A", new DeviceOffset(new Vector3(float.NaN, 0f, 0f), 0f)));
            Assert.Throws<ArgumentException>(() => table.Add("A", new DeviceOffset(Vector3.Zero, 50f)));
            Assert.AreEqual(0, table.Count);
        }
    }
}
