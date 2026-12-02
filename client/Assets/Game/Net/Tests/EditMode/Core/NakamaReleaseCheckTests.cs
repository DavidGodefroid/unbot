using System.Collections.Generic;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>Règle des builds de release sur l'adresse du serveur.</summary>
    public sealed class NakamaReleaseCheckTests
    {
        [TestCase("https", "play.example.org", "cle-de-prod", 0)]
        [TestCase("http", "localhost", "cle-de-prod", 0)]
        [TestCase("http", "127.0.0.1", "cle-de-prod", 0)]
        [TestCase("https", " play.example.org ", "cle-de-prod", 0)]
        [TestCase("http", "play.example.org", "cle-de-prod", 1)]
        [TestCase("", "play.example.org", "cle-de-prod", 1)]
        [TestCase(null, "play.example.org", "cle-de-prod", 1)]
        [TestCase("http", "localhost.example.org", "cle-de-prod", 1)]
        [TestCase("http", "127.0.0.10", "cle-de-prod", 1)]
        [TestCase("http", "::1", "cle-de-prod", 1)]
        [TestCase("https", "", "cle-de-prod", 1)]
        [TestCase("https", "   ", "cle-de-prod", 1)]
        [TestCase("https", null, "cle-de-prod", 1)]
        [TestCase("https", "play.example.org", NakamaEndpoint.DevelopmentServerKey, 1)]
        [TestCase("http", "localhost", NakamaEndpoint.DevelopmentServerKey, 1)]
        [TestCase("https", "play.example.org", "", 1)]
        [TestCase("https", "play.example.org", null, 1)]
        [TestCase("http", "play.example.org", NakamaEndpoint.DevelopmentServerKey, 2)]
        [TestCase(null, null, null, 2)]
        public void ReleaseBuildRequiresHttpsARealKeyAndAHost(string scheme, string host, string serverKey, int problems)
        {
            IReadOnlyList<string> found = NakamaReleaseCheck.Problems(scheme, host, serverKey);

            Assert.AreEqual(problems, found.Count, string.Join(" ; ", found));
            Assert.AreEqual(problems == 0, NakamaReleaseCheck.IsFitForRelease(scheme, host, serverKey));
            foreach (string problem in found)
            {
                Assert.IsNotEmpty(problem);
                if (!string.IsNullOrEmpty(serverKey))
                {
                    StringAssert.DoesNotContain(serverKey, problem, "un message de build ne cite jamais la clé");
                }
            }
        }

        [Test]
        public void EndpointAppliesTheSameRule()
        {
            Assert.IsTrue(new NakamaEndpoint("http", "localhost", 7350, "cle-de-prod").IsFitForRelease);
            Assert.IsFalse(new NakamaEndpoint("http", "::1", 7350, "cle-de-prod").IsFitForRelease);
            Assert.IsFalse(NakamaEndpoint.Development.IsFitForRelease);
        }
    }
}
