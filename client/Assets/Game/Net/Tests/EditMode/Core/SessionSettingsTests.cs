using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Game.Net.Tests
{
    public sealed class SessionSettingsTests
    {
        [Test]
        public void DeviceIdIsCreatedOnceThenKept()
        {
            var store = new MemoryStore();

            string first = DeviceIdentity.GetOrCreate(store);
            string second = DeviceIdentity.GetOrCreate(store);

            Assert.AreEqual(first, second);
            Assert.AreEqual(36, first.Length, "un UUID, dans les 10 à 128 octets exigés par Nakama");
            Assert.IsTrue(DeviceIdentity.IsValid(first));
            Assert.AreEqual(first, store.Read(DeviceIdentity.StoreKey));
            Assert.AreNotEqual(first, DeviceIdentity.GetOrCreate(new MemoryStore()), "aléatoire : rien ne vient du matériel");
        }

        [Test]
        public void ForgottenOrCorruptedDeviceIdIsReplaced()
        {
            var store = new MemoryStore();
            string first = DeviceIdentity.GetOrCreate(store);

            DeviceIdentity.Forget(store);
            string second = DeviceIdentity.GetOrCreate(store);
            store.Write(DeviceIdentity.StoreKey, "trop court");
            string third = DeviceIdentity.GetOrCreate(store);

            Assert.AreNotEqual(first, second);
            Assert.AreNotEqual(second, third);
            Assert.IsTrue(DeviceIdentity.IsValid(third));
        }

        [TestCase("0123456789", true)]
        [TestCase("012345678", false)]
        [TestCase("avec espace 123", false)]
        [TestCase("tabulation\t12345", false)]
        [TestCase("accentué-123456", false)]
        [TestCase(null, false)]
        public void DeviceIdShape(string id, bool valid)
        {
            Assert.AreEqual(valid, DeviceIdentity.IsValid(id));
            Assert.IsTrue(DeviceIdentity.IsValid(new string('a', 128)));
            Assert.IsFalse(DeviceIdentity.IsValid(new string('a', 129)));
        }

        [Test]
        public void EndpointDefaultsToTheLocalDevelopmentServer()
        {
            NakamaEndpoint endpoint = NakamaEndpoint.FromEnvironment(name => null);

            Assert.AreEqual("http://localhost:7350", endpoint.Scheme + "://" + endpoint.Host + ":" + endpoint.Port);
            Assert.AreEqual(NakamaEndpoint.DevelopmentServerKey, endpoint.ServerKey);
            Assert.IsTrue(endpoint.IsLocal);
            Assert.IsFalse(endpoint.IsFitForRelease);
        }

        [TestCase("play.example.org", null, null, "https://play.example.org:443")]
        [TestCase("play.example.org:7350", null, null, "https://play.example.org:7350")]
        [TestCase("play.example.org", "8443", null, "https://play.example.org:8443")]
        [TestCase("staging.lan", "7350", "http", "http://staging.lan:7350")]
        [TestCase("127.0.0.1", null, null, "http://127.0.0.1:7350")]
        [TestCase("  ", " ", "", "http://localhost:7350")]
        public void EndpointReadsNakamaHost(string host, string port, string scheme, string expected)
        {
            var env = new Dictionary<string, string> { { "NAKAMA_HOST", host }, { "NAKAMA_PORT", port }, { "NAKAMA_SCHEME", scheme }, { "NAKAMA_SERVER_KEY", "k" } };

            NakamaEndpoint endpoint = NakamaEndpoint.FromEnvironment(name => env[name]);

            Assert.AreEqual(expected, endpoint.Scheme + "://" + endpoint.Host + ":" + endpoint.Port);
            Assert.AreEqual("k", endpoint.ServerKey);
        }

        [Test]
        public void OnlyARemoteHttpsServerWithItsOwnKeyIsFitForRelease()
        {
            Assert.IsTrue(new NakamaEndpoint("https", "play.example.org", 443, "k").IsFitForRelease);
            Assert.IsFalse(new NakamaEndpoint("http", "play.example.org", 7350, "k").IsFitForRelease);
            Assert.IsFalse(new NakamaEndpoint("https", "play.example.org", 443, NakamaEndpoint.DevelopmentServerKey).IsFitForRelease);
        }

        [Test]
        public void EndpointRejectsNonsense()
        {
            Assert.Throws<ArgumentException>(() => new NakamaEndpoint("ftp", "h", 1, "k"));
            Assert.Throws<ArgumentException>(() => new NakamaEndpoint("http", " ", 1, "k"));
            Assert.Throws<ArgumentException>(() => new NakamaEndpoint("http", "h", 0, "k"));
            Assert.Throws<ArgumentException>(() => new NakamaEndpoint("http", "h", 1, string.Empty));
            Assert.Throws<ArgumentException>(() => NakamaEndpoint.FromEnvironment(name => name == "NAKAMA_PORT" ? "abc" : null));
        }

        internal sealed class MemoryStore : IKeyValueStore
        {
            private readonly Dictionary<string, string> _values = new Dictionary<string, string>();

            public string Read(string key) => _values.TryGetValue(key, out string value) ? value : null;

            public void Write(string key, string value) => _values[key] = value;

            public void Remove(string key) => _values.Remove(key);
        }
    }
}
