using Game.AR.Tiers;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Niveau d'appareil suivi au fil des images. Sans Unity.</summary>
    public sealed class TierTrackerTests
    {
        [Test]
        public void TheTierIsUnknownUntilTheFirstAnswer()
        {
            var tracker = new TierTracker();
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 10f));
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 14.9f));
            Assert.IsFalse(tracker.IsKnown);
            Assert.IsFalse(tracker.UsesPlanes, "inconnu : la profondeur reste la source");
            Assert.IsTrue(tracker.Update(true, DeviceTier.A, 15f));
            Assert.IsTrue(tracker.IsKnown);
            Assert.AreEqual(DeviceTier.A, tracker.Tier);
            Assert.IsFalse(tracker.UsesPlanes);
        }

        [Test]
        public void WithoutAnswerTierCIsKeptAfterTheTimeout()
        {
            var tracker = new TierTracker { Timeout = 5f };
            tracker.Update(false, DeviceTier.A, 2f);
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 6.9f));
            Assert.IsTrue(tracker.Update(false, DeviceTier.A, 7f));
            Assert.IsTrue(tracker.IsKnown);
            Assert.IsTrue(tracker.TimedOut);
            Assert.AreEqual(DeviceTier.C, tracker.Tier);
            Assert.IsTrue(tracker.UsesPlanes);
        }

        [Test]
        public void ALaterAnswerWinsAsArCoreCanSayCThenB()
        {
            var tracker = new TierTracker();
            tracker.Update(true, DeviceTier.C, 0f);
            Assert.IsTrue(tracker.UsesPlanes);
            Assert.IsTrue(tracker.Update(true, DeviceTier.B, 0.5f));
            Assert.AreEqual(DeviceTier.B, tracker.Tier);
            Assert.IsFalse(tracker.UsesPlanes);
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 20f), "une image sans réponse ne change rien");
            Assert.AreEqual(DeviceTier.B, tracker.Tier);

            var late = new TierTracker { Timeout = 1f };
            late.Update(false, DeviceTier.C, 0f);
            late.Update(false, DeviceTier.C, 1f);
            Assert.IsTrue(late.Update(true, DeviceTier.B, 2f));
            Assert.IsFalse(late.TimedOut);
            Assert.AreEqual(DeviceTier.B, late.Tier);
        }
    }
}
