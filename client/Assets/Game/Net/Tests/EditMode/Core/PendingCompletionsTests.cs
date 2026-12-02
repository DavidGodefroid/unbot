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
    }
}
