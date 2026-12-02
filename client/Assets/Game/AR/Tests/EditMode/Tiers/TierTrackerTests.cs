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

        [Test]
        public void TheTimeoutIsCountedFromTheStartOfTheArSession()
        {
            // Avertissement, permissions : la session AR peut démarrer longtemps après la première image.
            var tracker = new TierTracker { Timeout = 5f };
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 0f, sessionRunning: false));
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 30f, sessionRunning: false));
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 30f));
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 34.9f), "5 s depuis le démarrage de la session, pas depuis la première image");
            Assert.IsFalse(tracker.IsKnown);
            Assert.IsTrue(tracker.Update(false, DeviceTier.A, 35f));
            Assert.IsTrue(tracker.TimedOut);
        }

        [Test]
        public void AHeldTierIgnoresALateAnswerUntilReleased()
        {
            // Relecture de la PR #445 : C retenu après 5 s, la partie commence, puis ARCore répond B.
            // La grille ne doit pas être vidée en pleine partie : la bascule attend le prochain scan.
            var tracker = new TierTracker { Timeout = 5f };
            tracker.Update(false, DeviceTier.C, 0f);
            Assert.IsTrue(tracker.Update(false, DeviceTier.C, 5f));
            tracker.Held = true;
            Assert.IsFalse(tracker.Update(true, DeviceTier.B, 6f));
            Assert.AreEqual(DeviceTier.C, tracker.Tier);
            Assert.IsTrue(tracker.UsesPlanes, "la grille reste celle des plans");
            Assert.IsFalse(tracker.Update(false, DeviceTier.A, 7f), "toujours rien sans réponse");
            Assert.AreEqual(DeviceTier.C, tracker.Tier);

            tracker.Held = false;
            Assert.IsTrue(tracker.Update(false, DeviceTier.A, 8f), "la dernière réponse s'applique au relâchement");
            Assert.AreEqual(DeviceTier.B, tracker.Tier);
            Assert.IsFalse(tracker.TimedOut);
            Assert.IsFalse(tracker.UsesPlanes);
        }

        [Test]
        public void HoldingBeforeAnyAnswerStillLetsTheFirstAnswerIn()
        {
            var tracker = new TierTracker { Held = true };
            Assert.IsTrue(tracker.Update(true, DeviceTier.B, 0f));
            Assert.AreEqual(DeviceTier.B, tracker.Tier);
            Assert.IsFalse(tracker.Update(true, DeviceTier.C, 1f));
            Assert.AreEqual(DeviceTier.B, tracker.Tier);
        }
    }
}
