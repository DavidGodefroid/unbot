using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Game.AR.Coloc;
using NUnit.Framework;

namespace Game.AR.Tests.Coloc
{
    /// <summary>Chargement de <c>Resources/DeviceOffsets.json</c> et repli sur la valeur générique.</summary>
    public sealed class DeviceOffsetSourceTests
    {
        const string Model = "Pixel 8";

        readonly List<string> _warnings = new List<string>();

        static readonly Vector3 GenericOffset = new Vector3(0f, -0.055f, -0.008f);

        [SetUp]
        public void Clear() => _warnings.Clear();

        [Test]
        public void TheGenericValueIsTheOneOfAnnexE()
        {
            Assert.AreEqual(GenericOffset, DeviceOffsetTable.Generic.CameraToScreenCenter);
            Assert.AreEqual("DeviceOffsets", DeviceOffsetSource.ResourcePath, "Resources.Load prend le chemin sans extension");
        }

        [Test]
        public void AMissingResourceFallsBackToTheGenericValue()
        {
            DeviceOffsetTable table = DeviceOffsetSource.Load(null, NeverCalled, _warnings.Add);
            Assert.AreEqual(0, table.Count);
            Assert.AreEqual(GenericOffset, table.CameraToScreenCenter(Model));
            Assert.AreEqual(440f, table.Dpi(Model, 440f), "densité du système gardée");
            Assert.AreEqual(1, _warnings.Count);
            StringAssert.Contains("absent", _warnings[0]);
        }

        [TestCase("")]
        [TestCase("  \n")]
        public void AnEmptyFileFallsBackToTheGenericValue(string text)
        {
            DeviceOffsetTable table = DeviceOffsetSource.Load(text, NeverCalled, _warnings.Add);
            Assert.AreEqual(GenericOffset, table.CameraToScreenCenter(Model));
            Assert.AreEqual(1, _warnings.Count);
        }

        [Test]
        public void AnUnreadableFileFallsBackToTheGenericValue()
        {
            // JsonUtility lève ArgumentException sur un texte qui n'est pas du JSON.
            DeviceOffsetTable table = DeviceOffsetSource.Load("{pas du json", _ => throw new ArgumentException("JSON parse error"), _warnings.Add);
            Assert.AreEqual(0, table.Count);
            Assert.AreEqual(GenericOffset, table.CameraToScreenCenter(Model));
            StringAssert.Contains("illisible", _warnings[0]);

            DeviceOffsetSource.Load("{}", _ => throw new FormatException("nombre"), _warnings.Add);
            Assert.AreEqual(2, _warnings.Count);

            DeviceOffsetSource.Load("{}", _ => null, _warnings.Add);
            Assert.AreEqual(3, _warnings.Count, "aucun tableau models");
        }

        [Test]
        public void MeasuredModelsAreUsedAndOthersKeepTheGenericValue()
        {
            DeviceOffsetTable table = DeviceOffsetSource.Load("{}", _ => new[]
            {
                new DeviceOffsetEntry(Model, new[] { 0.01f, -0.06f, -0.009f }, 420f),
                new DeviceOffsetEntry("iPhone15,2", new[] { -0.02f, -0.05f, -0.008f }, 0f),
            }, _warnings.Add);

            Assert.AreEqual(2, table.Count);
            Assert.AreEqual(new Vector3(0.01f, -0.06f, -0.009f), table.CameraToScreenCenter(Model));
            Assert.AreEqual(420f, table.Dpi(Model, 440f));
            Assert.AreEqual(440f, table.Dpi("iPhone15,2", 440f), "0 : densité du système");
            Assert.AreEqual(GenericOffset, table.CameraToScreenCenter("Inconnu"));
            Assert.IsEmpty(_warnings);
        }

        [Test]
        public void AnInvalidEntryIsSkippedAlone()
        {
            DeviceOffsetTable table = DeviceOffsetSource.Load("{}", _ => new[]
            {
                new DeviceOffsetEntry("Deux valeurs", new[] { 0f, -0.05f }, 0f),
                new DeviceOffsetEntry("Sans valeurs", null, 0f),
                new DeviceOffsetEntry("Trop loin", new[] { 0f, -0.5f, 0f }, 0f),
                new DeviceOffsetEntry(string.Empty, new[] { 0f, -0.05f, 0f }, 0f),
                new DeviceOffsetEntry(Model, new[] { 0.01f, -0.06f, -0.009f }, 0f),
            }, _warnings.Add);

            Assert.AreEqual(1, table.Count);
            Assert.AreEqual(new Vector3(0.01f, -0.06f, -0.009f), table.CameraToScreenCenter(Model));
            Assert.AreEqual(GenericOffset, table.CameraToScreenCenter("Trop loin"));
            Assert.AreEqual(4, _warnings.Count);
        }

        [Test]
        public void WithoutWarningSinkTheFallbackIsSilent()
        {
            Assert.AreEqual(GenericOffset, DeviceOffsetSource.Load(null, NeverCalled, null).CameraToScreenCenter(Model));
            Assert.Throws<ArgumentNullException>(() => DeviceOffsetSource.Load("{}", null, null));
        }

        [Test]
        public void TheShippedFileIsAResourceWithItsMeta()
        {
            string ar = FindArFolder();
            string file = Path.Combine(ar, "Resources", DeviceOffsetSource.ResourcePath + ".json");
            Assert.IsTrue(File.Exists(file), "Resources.Load ne voit que les dossiers Resources/");
            StringAssert.Contains("guid: 41f19646d9a0460fb3ff08a725583c90", File.ReadAllText(file + ".meta"), "GUID d'origine gardé");
            Assert.IsFalse(File.Exists(Path.Combine(ar, "DeviceOffsets.json")), "plus d'exemplaire hors de Resources/");
            StringAssert.Contains("\"models\"", File.ReadAllText(file));
        }

        static IReadOnlyList<DeviceOffsetEntry> NeverCalled(string text)
        {
            throw new AssertionException("décodeur appelé sans texte à lire");
        }

        /// <summary>client/Assets/Game/AR, cherché depuis UNBOT_ROOT (tools/check.sh), le dossier
        /// courant (Unity : client/) et celui des tests.</summary>
        static string FindArFolder()
        {
            foreach (string start in new[] { Environment.GetEnvironmentVariable("UNBOT_ROOT"), Environment.CurrentDirectory, AppContext.BaseDirectory })
            {
                for (DirectoryInfo dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    foreach (string candidate in new[] { Path.Combine(dir.FullName, "client", "Assets", "Game", "AR"), Path.Combine(dir.FullName, "Assets", "Game", "AR") })
                    {
                        if (Directory.Exists(Path.Combine(candidate, "Coloc")))
                        {
                            return candidate;
                        }
                    }
                }
            }

            Assert.Fail("client/Assets/Game/AR introuvable");
            return null;
        }
    }
}
