using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class InfoScreensTests
    {
        [Test]
        public void Settings_are_saved_at_each_change_and_announce_language_and_hand()
        {
            string saved = null;
            var screen = new SettingsScreen(new PlayerSettings(), text => saved = text);
            LanguagePreference? language = null;
            Handedness? hand = null;
            screen.LanguageChanged += l => language = l;
            screen.HandChanged += h => hand = h;

            screen.SetVolume(0.43f);
            Assert.AreEqual(40, screen.VolumePercent, "pas de 10 %");
            Assert.AreEqual(0.4f, PlayerSettings.Parse(saved).Volume, 1e-6f);
            screen.ToggleHaptics();
            Assert.IsFalse(PlayerSettings.Parse(saved).Haptics);
            screen.NextLanguage();
            Assert.AreEqual(LanguagePreference.French, language);
            Assert.AreEqual(TextKey.SettingsLanguageFrench, SettingsScreen.LanguageKeyOf(screen.Settings.Language));
            screen.NextLanguage();
            Assert.AreEqual(TextKey.SettingsLanguageEnglish, SettingsScreen.LanguageKeyOf(screen.Settings.Language));
            screen.NextLanguage();
            Assert.AreEqual(LanguagePreference.System, PlayerSettings.Parse(saved).Language);
            Assert.AreEqual(TextKey.SettingsLanguageSystem, SettingsScreen.LanguageKeyOf(screen.Settings.Language));
            screen.ToggleHand();
            Assert.AreEqual(Handedness.Left, hand);
            Assert.IsTrue(PlayerSettings.Parse(saved).ControlsOnLeft);
            Assert.AreEqual(TextKey.SettingsHandLeft, SettingsScreen.HandKeyOf(Handedness.Left));
            Assert.AreEqual(TextKey.SettingsHandRight, SettingsScreen.HandKeyOf(Handedness.Right));
        }

        [Test]
        public void The_zone_shows_the_cell_threat_or_the_fixed_threat_without_location()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            var rig = new SimRig(room, options: new GameSimulationOptions { Cell = "891f1d48a37ffff" });
            rig.Backend.ThreatLevel = 4;
            ZoneInfo unknown = ZoneInfo.From(rig.Sim, true, 2);
            Assert.IsFalse(unknown.Known);
            Assert.AreEqual(TextKey.ZoneUnknown, unknown.MessageKey);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.CellThreatLevel > 0, 5));
            ZoneInfo cell = ZoneInfo.From(rig.Sim, true, 2);
            Assert.AreEqual(4, cell.ThreatLevel);
            Assert.AreEqual(TextKey.ZoneThreat, cell.MessageKey);

            ZoneInfo fixedThreat = ZoneInfo.From(rig.Sim, false, 2);
            Assert.AreEqual(2, fixedThreat.ThreatLevel);
            Assert.IsTrue(fixedThreat.FixedThreat);
            Assert.AreEqual(TextKey.ZoneFixedThreat, fixedThreat.MessageKey);
        }

        [Test]
        public void The_licence_screen_starts_with_the_game_and_names_a_licence_for_each_component()
        {
            Assert.AreEqual("Unbot", Credits.Lines[0].Component);
            Assert.AreEqual("Apache-2.0", Credits.Lines[0].License);
            Assert.IsTrue(Credits.Lines.All(line => line.Component.Length > 0 && line.License.Length > 0));
        }

        /// <summary>Chaque paquet du manifeste (hors modules intégrés, test et cœur du jeu) a sa ligne.</summary>
        [Test]
        public void Every_package_of_the_manifest_has_a_line_on_the_licence_screen()
        {
            var names = new Dictionary<string, string>
            {
                ["com.cysharp.unitask"] = "UniTask",
                ["com.heroiclabs.nakama-unity"] = "Nakama Unity SDK",
                ["com.unity.inputsystem"] = "Input System",
                ["com.unity.mathematics"] = "Unity Mathematics",
                ["com.unity.render-pipelines.universal"] = "Universal Render Pipeline",
                ["com.unity.xr.arcore"] = "ARCore XR Plug-in",
                ["com.unity.xr.arfoundation"] = "AR Foundation",
                ["com.unity.xr.arkit"] = "ARKit XR Plug-in",
                ["jp.hadashikick.vcontainer"] = "VContainer",
            };
            string manifest = File.ReadAllText(Path.Combine(SimRig.Root(), "client", "Packages", "manifest.json"));
            string[] packages = Regex.Matches(manifest, "\"([a-z0-9.-]+)\"\\s*:\\s*\"").Select(m => m.Groups[1].Value)
                .Where(p => !p.StartsWith("com.unity.modules.", StringComparison.Ordinal) && p != "com.unity.test-framework" && p != "dev.unbot.core")
                .ToArray();
            Assert.Greater(packages.Length, 5);
            foreach (string package in packages)
            {
                Assert.IsTrue(names.TryGetValue(package, out string component), $"{package} : paquet nouveau, ajouter sa ligne à Credits et ici");
                Assert.IsTrue(Credits.Lines.Any(line => line.Component.Contains(component)), component);
            }
        }
    }
}
