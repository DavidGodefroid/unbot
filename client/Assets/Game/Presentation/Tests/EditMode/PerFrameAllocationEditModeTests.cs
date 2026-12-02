using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Les travaux d'image de <see cref="PerFrameAllocationTests"/>, mesurés dans Unity (mono, IL2CPP
    /// exclu) par le compteur <c>GC.Alloc</c> du profileur : contrainte
    /// <c>UnityEngine.TestTools.Constraints.Is.Not.AllocatingGCMemory()</c> de com.unity.test-framework
    /// 1.4.6 (<c>UnityEngine.TestRunner/Assertions/AllocatingGCMemoryConstraint.cs</c>, lu sur le
    /// miroir du paquet). ÉCRIT SANS ÉDITEUR, NON COMPILÉ (CI client.yml).
    /// </summary>
    public sealed class PerFrameAllocationEditModeTests
    {
        private static IEnumerable<TestCaseData> Frames()
        {
            return PerFrameAllocationTests.Scenarios().Select(s => new TestCaseData(s.Frame).SetName(s.Name));
        }

        [TestCaseSource(nameof(Frames))]
        public void A_per_frame_update_does_not_allocate(Action frame)
        {
            Assert.That(() => frame(), Is.Not.AllocatingGCMemory());
        }
    }
}
