using System;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Filtre d'intention Android du lien <c>unbot://squad</c> (ADR 0011, point 1).</summary>
    public sealed class DeepLinkManifestTests
    {
        // Forme du manifeste de unityLibrary : supposée, non relevée sur un projet généré par Unity 6000.3.
        private const string Manifest = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\" xmlns:tools=\"http://schemas.android.com/tools\">\n"
            + "  <application>\n"
            + "    <activity android:name=\"com.unity3d.player.Other\" />\n"
            + "    <activity android:name=\"com.unity3d.player.UnityPlayerGameActivity\" android:exported=\"true\">\n"
            + "      <intent-filter>\n"
            + "        <action android:name=\"android.intent.action.MAIN\" />\n"
            + "        <category android:name=\"android.intent.category.LAUNCHER\" />\n"
            + "      </intent-filter>\n"
            + "    </activity>\n"
            + "  </application>\n"
            + "</manifest>\n";

        [Test]
        public void The_launcher_activity_receives_a_browsable_view_filter_for_unbot_squad()
        {
            string patched = DeepLinkManifest.AddToLauncherActivity(Manifest);
            Assert.That(patched, Does.StartWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>"));
            XDocument document = XDocument.Parse(patched);
            XElement launcher = document.Descendants("activity").Single(DeepLinkManifest.IsLauncher);
            XElement filter = launcher.Elements("intent-filter").Single(DeepLinkManifest.HandlesSquadLinks);
            string[] categories = filter.Elements("category").Select(c => (string)c.Attribute(DeepLinkManifest.Android + "name")).ToArray();
            CollectionAssert.AreEquivalent(new[] { "android.intent.category.DEFAULT", "android.intent.category.BROWSABLE" }, categories);
            XElement other = document.Descendants("activity").First();
            Assert.IsEmpty(other.Elements(), "les autres activités ne changent pas");
            Assert.AreEqual(2, launcher.Elements("intent-filter").Count(), "le filtre de lancement reste");
        }

        [Test]
        public void Applying_twice_changes_nothing()
        {
            string once = DeepLinkManifest.AddToLauncherActivity(Manifest);
            Assert.AreEqual(once, DeepLinkManifest.AddToLauncherActivity(once));
        }

        [Test]
        public void A_manifest_without_launcher_is_an_error()
        {
            string none = Manifest.Replace("android.intent.category.LAUNCHER", "android.intent.category.DEFAULT");
            Assert.Throws<InvalidOperationException>(() => DeepLinkManifest.AddToLauncherActivity(none));
        }
    }
}
