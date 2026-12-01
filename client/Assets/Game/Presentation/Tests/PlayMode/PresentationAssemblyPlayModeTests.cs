using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class PresentationAssemblyPlayModeTests
    {
        [Test]
        public void SeesGameCore()
        {
            Assert.AreEqual("Game.Core", PresentationAssembly.CoreAssemblyName);
        }
    }
}
