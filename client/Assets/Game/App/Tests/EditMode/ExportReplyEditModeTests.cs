using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Réponse de <c>rpc_export_data</c> : <c>api_version</c> lue (docs/rpc.md).
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ (CI client.yml) : ExportReply dépend de Game.Net.</summary>
    public sealed class ExportReplyEditModeTests
    {
        [TestCase("{\"api_version\": \"1.0\", \"profile\": {}}", AccountOutcome.Done)]
        [TestCase("{\"api_version\": \"1.7\"}", AccountOutcome.Done)]
        [TestCase("{\"api_version\": \"2.0\"}", AccountOutcome.Failed)]
        [TestCase("{\"api_version\": \"un\"}", AccountOutcome.Failed)]
        [TestCase("{\"api_version\": 1}", AccountOutcome.Failed)]
        [TestCase("{\"profile\": {}}", AccountOutcome.Failed)]
        [TestCase("[]", AccountOutcome.Failed)]
        [TestCase("pas du JSON", AccountOutcome.Failed)]
        [TestCase("{\"error\": {\"code\": \"INTERNAL\", \"message\": \"x\"}}", AccountOutcome.Failed)]
        public void An_export_is_kept_only_with_an_api_version_of_the_same_major(string body, AccountOutcome expected)
        {
            Assert.AreEqual(expected, ExportReply.Check(body));
        }
    }
}
