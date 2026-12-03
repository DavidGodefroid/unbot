using Game.AR.TierD;
using NUnit.Framework;

namespace Game.AR.Tests.TierD
{
    /// <summary>Choix du parcours AR, de l'installation ou du niveau D (ADR 0016, point 1). Sans Unity.</summary>
    public sealed class ArAvailabilityDeciderTests
    {
        [TestCase(ArSessionStatus.Ready)]
        [TestCase(ArSessionStatus.SessionInitializing)]
        [TestCase(ArSessionStatus.SessionTracking)]
        public void ASupportedDeviceKeepsTheArRoute(ArSessionStatus status)
        {
            var decider = new ArAvailabilityDecider();
            Assert.AreEqual(ArRoute.Pending, decider.Update(ArSessionStatus.CheckingAvailability, 0.0));
            Assert.AreEqual(ArRoute.ArFoundation, decider.Update(status, 0.5));
            Assert.IsTrue(decider.IsFinal);
            Assert.AreEqual(ArRoute.ArFoundation, decider.Update(ArSessionStatus.Unsupported, 1.0), "définitif");
        }

        [Test]
        public void AnUnsupportedDeviceGoesToTierD()
        {
            var decider = new ArAvailabilityDecider();
            decider.Update(ArSessionStatus.None, 0.0);
            Assert.AreEqual(ArRoute.TierD, decider.Update(ArSessionStatus.Unsupported, 0.2));
            Assert.AreEqual(ArFallbackReason.Unsupported, decider.Reason);
            Assert.AreEqual(ArRoute.TierD, decider.Update(ArSessionStatus.Ready, 0.3), "définitif");
        }

        [Test]
        public void OnIosAnUnsupportedDeviceIsUnavailableNotTierD()
        {
            var decider = new ArAvailabilityDecider(tierDAllowed: false);
            Assert.AreEqual(ArRoute.Unavailable, decider.Update(ArSessionStatus.Unsupported, 0.0));
            Assert.IsTrue(decider.IsFinal);
        }

        [Test]
        public void ACheckThatNeverAnswersEndsInTierDAfterTheTimeout()
        {
            var decider = new ArAvailabilityDecider { CheckTimeout = 10.0 };
            Assert.AreEqual(ArRoute.Pending, decider.Update(ArSessionStatus.None, 100.0));
            Assert.AreEqual(ArRoute.Pending, decider.Update(ArSessionStatus.CheckingAvailability, 109.9));
            Assert.AreEqual(ArRoute.TierD, decider.Update(ArSessionStatus.CheckingAvailability, 110.0));
            Assert.AreEqual(ArFallbackReason.CheckTimedOut, decider.Reason);
        }

        [Test]
        public void AnInstallableDeviceIsOfferedTheInstallThenTakesTheArRoute()
        {
            var decider = new ArAvailabilityDecider();
            Assert.AreEqual(ArRoute.InstallArCore, decider.Update(ArSessionStatus.NeedsInstall, 0.0));
            Assert.IsFalse(decider.IsFinal);
            Assert.AreEqual(ArRoute.InstallArCore, decider.Update(ArSessionStatus.NeedsInstall, 60.0), "la question au joueur n'a pas de délai");
            decider.InstallRequested(61.0);
            Assert.AreEqual(ArRoute.Pending, decider.Update(ArSessionStatus.NeedsInstall, 61.0), "Install n'a pas encore commencé");
            Assert.AreEqual(ArRoute.Pending, decider.Update(ArSessionStatus.Installing, 62.0));
            Assert.AreEqual(ArRoute.ArFoundation, decider.Update(ArSessionStatus.Ready, 90.0));
        }

        [Test]
        public void ADeclinedInstallGoesToTierD()
        {
            var decider = new ArAvailabilityDecider();
            decider.Update(ArSessionStatus.NeedsInstall, 0.0);
            decider.InstallRequested(1.0);
            decider.Update(ArSessionStatus.Installing, 1.1);
            Assert.AreEqual(ArRoute.TierD, decider.Update(ArSessionStatus.NeedsInstall, 5.0));
            Assert.AreEqual(ArFallbackReason.InstallDeclined, decider.Reason);
        }

        [Test]
        public void AFailedInstallGoesToTierD()
        {
            var decider = new ArAvailabilityDecider();
            decider.Update(ArSessionStatus.NeedsInstall, 0.0);
            decider.InstallRequested(1.0);
            decider.Update(ArSessionStatus.Installing, 1.1);
            Assert.AreEqual(ArRoute.TierD, decider.Update(ArSessionStatus.Unsupported, 5.0));
            Assert.AreEqual(ArFallbackReason.InstallFailed, decider.Reason);

            var thrown = new ArAvailabilityDecider();
            thrown.Update(ArSessionStatus.NeedsInstall, 0.0);
            thrown.InstallRequested(1.0);
            thrown.InstallFailed();
            Assert.AreEqual(ArRoute.TierD, thrown.Route, "exception de Install");
        }

        [Test]
        public void AnInstallThatNeverEndsIsBounded()
        {
            var decider = new ArAvailabilityDecider { InstallTimeout = 300.0 };
            decider.Update(ArSessionStatus.NeedsInstall, 0.0);
            decider.InstallRequested(10.0);
            Assert.AreEqual(ArRoute.Pending, decider.Update(ArSessionStatus.NeedsInstall, 309.0), "Install jamais commencée");
            Assert.AreEqual(ArRoute.TierD, decider.Update(ArSessionStatus.NeedsInstall, 310.0));
            Assert.AreEqual(ArFallbackReason.InstallTimedOut, decider.Reason);

            var auto = new ArAvailabilityDecider { InstallTimeout = 300.0 };
            Assert.AreEqual(ArRoute.Pending, auto.Update(ArSessionStatus.Installing, 0.0), "installation lancée par ARSession (attemptUpdate)");
            Assert.AreEqual(ArRoute.TierD, auto.Update(ArSessionStatus.Installing, 300.0));
        }
    }
}
