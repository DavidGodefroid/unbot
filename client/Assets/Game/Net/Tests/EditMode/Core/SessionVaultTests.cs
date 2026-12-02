using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>Jetons de session gardés sur l'appareil.</summary>
    public sealed class SessionVaultTests
    {
        private CountingStore _store;
        private SessionVault _vault;

        [SetUp]
        public void SetUp()
        {
            _store = new CountingStore();
            _vault = new SessionVault(_store);
        }

        [Test]
        public void ARefreshCostsOneWriteEvenWhenTheSessionIsAnnouncedTwice()
        {
            // Le SDK lève ReceivedSessionUpdated et SignIn garde aussi la session : deux appels.
            Assert.IsTrue(_vault.Save("jeton.1", "rafraichissement.1"));
            Assert.IsFalse(_vault.Save("jeton.1", "rafraichissement.1"));
            Assert.AreEqual(1, _store.Writes, "un seul PlayerPrefs.Save() par rafraîchissement");

            Assert.IsTrue(_vault.Save("jeton.2", "rafraichissement.1"));
            Assert.AreEqual(2, _store.Writes);
            CollectionAssert.AreEqual(new[] { SessionVault.StoreKey }, _store.Keys, "les deux jetons sous une seule clé");
        }

        [Test]
        public void TokensComeBackAsTheyWereKept()
        {
            _vault.Save("jeton", "rafraichissement");

            Assert.IsTrue(new SessionVault(_store).TryLoad(out string auth, out string refresh));
            Assert.AreEqual("jeton", auth);
            Assert.AreEqual("rafraichissement", refresh);

            _vault.Save("sans-rafraichissement", null);
            Assert.IsTrue(new SessionVault(_store).TryLoad(out auth, out refresh));
            Assert.AreEqual("sans-rafraichissement", auth);
            Assert.AreEqual(string.Empty, refresh);
        }

        [Test]
        public void AnotherVaultOnTheSameStoreDoesNotRewriteWhatIsThere()
        {
            _vault.Save("jeton", "rafraichissement");

            Assert.IsFalse(new SessionVault(_store).Save("jeton", "rafraichissement"));
            Assert.AreEqual(1, _store.Writes);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("un-seul-morceau")]
        [TestCase("\nrafraichissement")]
        [TestCase("a\nb\nc")]
        public void MissingOrDamagedValueIsNoSession(string stored)
        {
            if (stored != null)
            {
                _store.Write(SessionVault.StoreKey, stored);
            }

            Assert.IsFalse(_vault.TryLoad(out string auth, out string refresh));
            Assert.IsNull(auth);
            Assert.IsNull(refresh);
        }

        [Test]
        public void ClearForgetsTheSessionAndWritesOnlyIfThereWasOne()
        {
            _vault.Clear();
            Assert.AreEqual(0, _store.Removals);

            _vault.Save("jeton", "rafraichissement");
            _vault.Clear();
            _vault.Clear();

            Assert.AreEqual(1, _store.Removals);
            Assert.IsFalse(_vault.TryLoad(out _, out _));
            Assert.IsTrue(_vault.Save("jeton", "rafraichissement"), "après un oubli, la même session est réécrite");
        }

        [Test]
        public void MalformedTokensAreRefused()
        {
            Assert.Throws<ArgumentException>(() => _vault.Save(null, "r"));
            Assert.Throws<ArgumentException>(() => _vault.Save(string.Empty, "r"));
            Assert.Throws<ArgumentException>(() => _vault.Save("a\nb", "r"));
            Assert.Throws<ArgumentException>(() => _vault.Save("a", "r\ns"));
            Assert.Throws<ArgumentNullException>(() => new SessionVault(null));
            Assert.AreEqual(0, _store.Writes);
        }

        private sealed class CountingStore : IKeyValueStore
        {
            private readonly Dictionary<string, string> _values = new Dictionary<string, string>();

            public int Writes { get; private set; }

            public int Removals { get; private set; }

            public ICollection<string> Keys => _values.Keys;

            public string Read(string key) => _values.TryGetValue(key, out string value) ? value : null;

            public void Write(string key, string value)
            {
                Writes++;
                _values[key] = value;
            }

            public void Remove(string key)
            {
                Removals++;
                _values.Remove(key);
            }
        }
    }
}
