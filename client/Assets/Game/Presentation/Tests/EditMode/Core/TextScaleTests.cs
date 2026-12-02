using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Taille du texte réglable (accessibilité) : 100, 125 ou 150 %.</summary>
    public sealed class TextScaleTests
    {
        [Test]
        public void The_text_size_cycles_is_saved_and_announced()
        {
            string saved = null;
            float announced = 0f;
            var screen = new SettingsScreen(new PlayerSettings(), text => saved = text);
            screen.TextScaleChanged += scale => announced = scale;
            Assert.AreEqual(100, screen.TextScalePercent);

            screen.NextTextScale();
            Assert.AreEqual(125, screen.TextScalePercent);
            Assert.AreEqual(1.25f, announced);
            Assert.AreEqual(1.25f, PlayerSettings.Parse(saved).TextScale);
            screen.NextTextScale();
            Assert.AreEqual(150, screen.TextScalePercent);
            Assert.AreEqual(1.5f, PlayerSettings.Parse(saved).TextScale);
            screen.NextTextScale();
            Assert.AreEqual(100, screen.TextScalePercent);
            Assert.AreEqual(1f, PlayerSettings.Parse(saved).TextScale);
        }

        [Test]
        public void The_text_size_is_always_one_of_the_offered_sizes()
        {
            Assert.AreEqual("volume=1.00;haptics=1;language=system;hand=right;text=1.50", new PlayerSettings { TextScale = 1.5f }.Serialize());
            Assert.AreEqual(1.25f, PlayerSettings.Parse("text=1.3").TextScale);
            Assert.AreEqual(1.5f, PlayerSettings.Parse("text=9").TextScale);
            Assert.AreEqual(1f, PlayerSettings.Parse("text=0.2").TextScale);
            Assert.AreEqual(1f, PlayerSettings.Parse("text=abc").TextScale);
            Assert.AreEqual(1f, new PlayerSettings { TextScale = float.NaN }.TextScale);
            CollectionAssert.AreEqual(new[] { 1f, 1.25f, 1.5f }, PlayerSettings.TextScales);
        }
    }
}
