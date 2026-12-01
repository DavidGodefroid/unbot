using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class NetAssemblyEditModeTests
    {
        [Test]
        public void SeesGameCore()
        {
            Assert.AreEqual("Game.Core", NetAssembly.CoreAssemblyName);
        }
    }
}
