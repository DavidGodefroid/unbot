using Game.AR.Tiers;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Règle de niveau d'appareil. Sans Unity.</summary>
    public sealed class DeviceTierRulesTests
    {
        [TestCase(CapabilitySupport.Supported, true, DeviceTier.A)]
        [TestCase(CapabilitySupport.Supported, false, DeviceTier.B)]
        [TestCase(CapabilitySupport.Unsupported, false, DeviceTier.C)]
        [TestCase(CapabilitySupport.Unsupported, true, DeviceTier.C)]
        public void TierFollowsReportedCapabilities(CapabilitySupport depth, bool meshing, DeviceTier expected)
        {
            Assert.IsTrue(DeviceTierRules.TryClassify(true, depth, meshing, out DeviceTier tier));
            Assert.AreEqual(expected, tier);
        }

        [Test]
        public void TierIsNotDecidedBeforeTheSessionStartsOrWhileSupportIsUnknown()
        {
            Assert.IsFalse(DeviceTierRules.TryClassify(false, CapabilitySupport.Supported, true, out _));
            Assert.IsFalse(DeviceTierRules.TryClassify(false, CapabilitySupport.Unsupported, false, out _));
            Assert.IsFalse(DeviceTierRules.TryClassify(true, CapabilitySupport.Unknown, true, out _));
        }
    }
}
