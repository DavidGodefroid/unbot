using System;
using Game.AR.World;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Relance d'une reconstruction en échec : délai croissant borné, un journal par cause.</summary>
    public sealed class RetryBackoffTests
    {
        [Test]
        public void DelayDoublesUpToTheCapAndResetsOnSuccess()
        {
            var retry = new RetryBackoff(0.25f, 8f);
            Assert.AreEqual(0.25f, retry.Delay);
            float[] expected = { 0.5f, 1f, 2f, 4f, 8f, 8f, 8f };
            foreach (float delay in expected)
            {
                retry.Failed(new InvalidOperationException("boom"));
                Assert.AreEqual(delay, retry.Delay);
            }

            Assert.AreEqual(expected.Length, retry.Failures);

            // En 30 s d'échecs continus : 7 tentatives au lieu de 120 toutes les 0,25 s.
            retry.Succeeded();
            Assert.AreEqual(0.25f, retry.Delay);
            Assert.AreEqual(0, retry.Failures);
            float elapsed = 0f;
            int attempts = 0;
            while (elapsed < 30f)
            {
                retry.Failed(new InvalidOperationException("boom"));
                elapsed += retry.Delay;
                attempts++;
            }

            Assert.AreEqual(7, attempts);
        }

        [Test]
        public void EachCauseIsReportedOnceUntilASuccess()
        {
            var retry = new RetryBackoff(0.25f, 8f);
            Assert.IsTrue(retry.Failed(new AggregateException(new InvalidOperationException("sol"))));
            Assert.IsFalse(retry.Failed(new AggregateException(new InvalidOperationException("sol"))), "même cause");
            Assert.IsFalse(retry.Failed(new InvalidOperationException("sol")), "même cause, sans enveloppe");
            Assert.IsTrue(retry.Failed(new IndexOutOfRangeException("grille")), "autre cause");
            Assert.IsTrue(retry.Failed(new InvalidOperationException("autre message")), "autre message");
            Assert.IsFalse(retry.Failed(new AggregateException(new IndexOutOfRangeException("grille"))), "cause déjà signalée qui revient");
            retry.Succeeded();
            Assert.IsTrue(retry.Failed(new InvalidOperationException("sol")), "signalée de nouveau après un succès");
        }

        [Test]
        public void SuccessBringsTheNextAttemptBackToTheBaseDelay()
        {
            var retry = new RetryBackoff(0.25f, 8f);
            Assert.IsTrue(retry.IsDue(0f), "première tentative tout de suite");
            float now = 0f;
            for (int n = 0; n < 6; n++)
            {
                retry.Started(now);
                Assert.IsFalse(retry.IsDue(now));
                retry.Failed(new InvalidOperationException("boom"), now + 0.01f);
                now = retry.NextAttempt;
            }

            Assert.AreEqual(8f, retry.Delay);

            // Tentative lancée à 8 s de délai, puis réussie : la suivante peut partir 0,25 s après
            // son lancement, pas 8 s après.
            retry.Started(now);
            Assert.AreEqual(now + 8f, retry.NextAttempt);
            retry.Succeeded();
            Assert.AreEqual(now + 0.25f, retry.NextAttempt, 1e-5f);
            Assert.IsFalse(retry.IsDue(now + 0.2f));
            Assert.IsTrue(retry.IsDue(now + 0.25f));

            // Succès signalé tard (reconstruction lente) : jamais d'échéance repoussée.
            retry.Started(now + 1f);
            retry.Succeeded();
            Assert.AreEqual(now + 1.25f, retry.NextAttempt, 1e-5f);
        }

        [TestCase(0f, 8f)]
        [TestCase(-1f, 8f)]
        [TestCase(1f, 0.5f)]
        [TestCase(float.NaN, 8f)]
        [TestCase(0.25f, float.PositiveInfinity)]
        public void InvalidDelaysAreRefused(float baseDelay, float maxDelay)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new RetryBackoff(baseDelay, maxDelay));
        }
    }
}
