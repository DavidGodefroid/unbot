using System;
using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class PendingCompletionsTests
    {
        [Test]
        public void PendingCompletionsReplacesKeepsOrderAndRemoves()
        {
            var queue = new PendingCompletions(2);

            Assert.IsNull(queue.Add("a", "1"));
            Assert.IsNull(queue.Add("b", "2"));
            Assert.IsNull(queue.Add("a", "3"), "même rencontre : remplacée sur place");
            Assert.IsTrue(queue.TryPeek(out string id, out string payload));
            Assert.AreEqual("a", id);
            Assert.AreEqual("3", payload);
            Assert.AreEqual("a", queue.Add("c", "4"));
            queue.Remove("b");
            queue.Remove("absent");
            Assert.AreEqual(1, queue.Count);
            queue.Remove("c");
            Assert.IsFalse(queue.TryPeek(out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PendingCompletions(0));
        }

        [Test]
        public void PostponedSummaryKeepsItsPlaceAndHoldsTheOnesBehindIt()
        {
            var queue = new PendingCompletions(3);
            TimeSpan second = TimeSpan.FromSeconds(1);
            queue.Add("a", "1");
            queue.Add("b", "2");

            Assert.AreEqual(1, queue.Postpone("a", second, second, TimeSpan.FromSeconds(3)));
            Assert.IsFalse(queue.TryPeekDue(TimeSpan.FromSeconds(1.9), out _, out _), "« b » attend derrière « a »");
            Assert.IsTrue(queue.TryPeekDue(TimeSpan.FromSeconds(2), out string id, out _));
            Assert.AreEqual("a", id);
            Assert.AreEqual(2, queue.Postpone("a", second, second, TimeSpan.FromSeconds(3)));
            Assert.IsFalse(queue.TryPeekDue(TimeSpan.FromSeconds(2.9), out _, out _));
            Assert.IsTrue(queue.TryPeekDue(TimeSpan.FromSeconds(3), out _, out _));
            Assert.AreEqual(2, queue.AttemptsOf("a"));
            Assert.AreEqual(0, queue.AttemptsOf("b"));
            Assert.AreEqual(0, queue.Postpone("absent", second, second, second));
            Assert.IsTrue(queue.TryGet("b", out string payload));
            Assert.AreEqual("2", payload);
            Assert.IsFalse(queue.TryGet("absent", out _));

            queue.Add("a", "3");
            Assert.AreEqual(0, queue.AttemptsOf("a"), "un résumé remplacé repart de zéro");
            Assert.IsTrue(queue.TryPeekDue(TimeSpan.Zero, out _, out _));
        }

        [TestCase(1, 2)]
        [TestCase(2, 4)]
        [TestCase(3, 8)]
        [TestCase(4, 10)]
        [TestCase(60, 10)]
        [TestCase(int.MaxValue, 10)]
        public void ReplayDelayDoublesUpToItsBound(int attempts, int seconds)
        {
            Assert.AreEqual(TimeSpan.FromSeconds(seconds), PendingCompletions.DelayAfter(attempts, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)));
        }
    }
}
