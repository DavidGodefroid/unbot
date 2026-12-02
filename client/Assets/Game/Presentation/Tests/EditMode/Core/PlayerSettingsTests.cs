using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class PlayerSettingsTests
    {
        [Test]
        public void Defaults_are_full_volume_haptics_on_system_language_and_right_hand()
        {
            var settings = PlayerSettings.Parse(null);
            Assert.AreEqual(1f, settings.Volume);
            Assert.IsTrue(settings.Haptics);
            Assert.AreEqual(LanguagePreference.System, settings.Language);
            Assert.AreEqual(Handedness.Right, settings.Hand);
            Assert.IsFalse(settings.ControlsOnLeft);
        }

        [Test]
        public void Settings_survive_a_round_trip()
        {
            var settings = new PlayerSettings { Volume = 0.25f, Haptics = false, Language = LanguagePreference.French, Hand = Handedness.Left };
            string text = settings.Serialize();
            Assert.AreEqual("volume=0.25;haptics=0;language=fr;hand=left", text);
            PlayerSettings back = PlayerSettings.Parse(text);
            Assert.AreEqual(0.25f, back.Volume);
            Assert.IsFalse(back.Haptics);
            Assert.AreEqual(LanguagePreference.French, back.Language);
            Assert.IsTrue(back.ControlsOnLeft, "gaucher : commandes à gauche");
            Assert.AreEqual(LanguagePreference.English, PlayerSettings.Parse("language=en").Language);
        }

        [Test]
        public void Unreadable_values_fall_back_to_their_default_and_the_volume_is_clamped()
        {
            PlayerSettings settings = PlayerSettings.Parse("volume=abc;haptics;=1;language=de;hand=up;other=1");
            Assert.AreEqual(1f, settings.Volume);
            Assert.IsTrue(settings.Haptics);
            Assert.AreEqual(LanguagePreference.System, settings.Language);
            Assert.AreEqual(Handedness.Right, settings.Hand);
            Assert.AreEqual(1f, PlayerSettings.Parse("volume=7").Volume);
            Assert.AreEqual(0f, PlayerSettings.Parse("volume=-1").Volume);
            Assert.AreEqual(1f, new PlayerSettings { Volume = float.NaN }.Volume);
        }
    }
}
