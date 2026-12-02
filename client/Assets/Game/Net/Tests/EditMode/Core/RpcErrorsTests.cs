using Game.Core.Contracts;
using Game.Net.Json;
using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class RpcErrorsTests
    {
        // Le tableau des codes de docs/rpc.md, ligne par ligne.
        [TestCase("UNAUTHENTICATED", BackendErrorCode.Unauthenticated)]
        [TestCase("INVALID_ARGUMENT", BackendErrorCode.InvalidArgument)]
        [TestCase("NOT_FOUND", BackendErrorCode.NotFound)]
        [TestCase("ALREADY_COMPLETED", BackendErrorCode.AlreadyCompleted)]
        [TestCase("EXPIRED", BackendErrorCode.Expired)]
        [TestCase("RATE_LIMITED", BackendErrorCode.RateLimited)]
        [TestCase("IMPLAUSIBLE", BackendErrorCode.Implausible)]
        [TestCase("VERSION_MISMATCH", BackendErrorCode.VersionMismatch)]
        [TestCase("SQUAD_FULL", BackendErrorCode.SquadFull)]
        [TestCase("BRAND_NEW_CODE", BackendErrorCode.Unknown)]
        [TestCase("not_found", BackendErrorCode.Unknown)]
        [TestCase("", BackendErrorCode.Unknown)]
        public void MapsEachContractCode(string code, BackendErrorCode expected)
        {
            JsonValue body = JsonValue.Parse("{ \"error\": { \"code\": \"" + code + "\", \"message\": \"pour les journaux\" } }");

            Assert.IsTrue(RpcErrors.TryRead(body, out BackendErrorCode actual, out string message));
            Assert.AreEqual(expected, actual);
            StringAssert.Contains("pour les journaux", message);
            Assert.AreEqual(expected, RpcErrors.FromCode(code));
        }

        [TestCase("{\"error\":\"boom\"}")]
        [TestCase("{\"error\":{}}")]
        [TestCase("{\"error\":{\"code\":42}}")]
        [TestCase("{\"error\":[]}")]
        public void MalformedErrorIsStillAnError(string json)
        {
            Assert.IsTrue(RpcErrors.TryRead(JsonValue.Parse(json), out BackendErrorCode code, out _));
            Assert.AreEqual(BackendErrorCode.Unknown, code);
        }

        [TestCase("{\"api_version\":\"1.0\"}")]
        [TestCase("{\"error\":null,\"api_version\":\"1.0\"}")]
        [TestCase("[]")]
        [TestCase("\"error\"")]
        public void SuccessBodyIsNotAnError(string json)
        {
            Assert.IsFalse(RpcErrors.TryRead(JsonValue.Parse(json), out BackendErrorCode code, out string message));
            Assert.AreEqual(BackendErrorCode.None, code);
            Assert.IsNull(message);
        }

        [TestCase("1.0", true)]
        [TestCase("1.7", true)]
        [TestCase("2.0", false)]
        [TestCase("0.9", false)]
        [TestCase("10.0", false)]
        [TestCase("1", false)]
        [TestCase("1.", false)]
        [TestCase(".0", false)]
        [TestCase("1.0.0", false)]
        [TestCase("v1.0", false)]
        [TestCase("+1.0", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void ComparesMajorVersions(string server, bool compatible)
        {
            Assert.AreEqual(compatible, ApiVersion.IsCompatible(server));
        }

        [Test]
        public void ParsesTheMajor()
        {
            Assert.IsTrue(ApiVersion.TryParseMajor("12.3", out int major));
            Assert.AreEqual(12, major);
            Assert.IsTrue(ApiVersion.IsCompatible("2.1", "2.0"));
        }
    }
}
