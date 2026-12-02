using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class AccountScreenTests
    {
        private sealed class FakeAccount : IAccountService
        {
            public List<string> Calls { get; } = new List<string>();

            public AccountOutcome Outcome { get; set; }

            public TaskCompletionSource<AccountOutcome> Pending { get; set; }

            public Task<AccountOutcome> LinkAsync(AccountProvider provider, CancellationToken cancellationToken)
            {
                Calls.Add("link " + provider);
                return Pending?.Task ?? Task.FromResult(Outcome);
            }

            public Task<AccountOutcome> DeleteAsync(CancellationToken cancellationToken)
            {
                Calls.Add("delete");
                return Outcome == AccountOutcome.Cancelled ? throw new InvalidOperationException("panne") : Task.FromResult(Outcome);
            }

            public Task<(AccountOutcome Outcome, string Location, string Content)> ExportAsync(CancellationToken cancellationToken)
            {
                Calls.Add("export");
                return Task.FromResult((Outcome, "/data/unbot-export.json", "{\"api_version\": \"1.0\"}"));
            }
        }

        [Test]
        public void Deletion_needs_the_confirmation_screen_then_announces_the_deleted_account()
        {
            var service = new FakeAccount();
            var screen = new AccountScreen(service);
            int deleted = 0;
            screen.Deleted += () => deleted++;

            screen.ConfirmDeletionAsync(default).Wait();
            CollectionAssert.IsEmpty(service.Calls, "sans écran de confirmation, rien n'est supprimé");
            screen.ArmDeletion();
            screen.DisarmDeletion();
            screen.ConfirmDeletionAsync(default).Wait();
            CollectionAssert.IsEmpty(service.Calls, "renoncer désarme");

            screen.ArmDeletion();
            screen.ConfirmDeletionAsync(default).Wait();
            CollectionAssert.AreEqual(new[] { "delete" }, service.Calls);
            Assert.AreEqual(1, deleted);
            Assert.AreEqual(TextKey.AccountDeleted, screen.MessageKey);
            screen.ConfirmDeletionAsync(default).Wait();
            Assert.AreEqual(1, service.Calls.Count, "une confirmation ne sert qu'une fois");
        }

        [Test]
        public void A_failed_or_offline_deletion_keeps_the_account()
        {
            var service = new FakeAccount { Outcome = AccountOutcome.Offline };
            var screen = new AccountScreen(service);
            int deleted = 0;
            screen.Deleted += () => deleted++;
            screen.ArmDeletion();
            screen.ConfirmDeletionAsync(default).Wait();
            Assert.AreEqual(TextKey.AccountOffline, screen.MessageKey);
            service.Outcome = AccountOutcome.Cancelled; // le faux lève alors une exception
            screen.ArmDeletion();
            screen.ConfirmDeletionAsync(default).Wait();
            Assert.AreEqual(TextKey.AccountFailed, screen.MessageKey);
            Assert.AreEqual(0, deleted);
            Assert.IsFalse(screen.IsBusy);
        }

        [Test]
        public void Export_gives_the_file_location_and_link_reports_each_outcome()
        {
            var service = new FakeAccount();
            var screen = new AccountScreen(service);
            screen.ExportAsync(default).Wait();
            Assert.AreEqual(TextKey.AccountExported, screen.MessageKey);
            Assert.AreEqual("/data/unbot-export.json", screen.ExportLocation);
            Assert.AreEqual("{\"api_version\": \"1.0\"}", screen.ExportContent, "le contenu s'affiche : le dossier privé est inaccessible");
            string copied = null;
            screen.CopyExport(text => copied = text);
            Assert.AreEqual(screen.ExportContent, copied, "copie dans le presse-papiers");
            Assert.AreEqual(TextKey.AccountCopied, screen.MessageKey);
            Assert.Throws<ArgumentNullException>(() => screen.CopyExport(null));

            screen.LinkAsync(AccountProvider.Apple, default).Wait();
            Assert.AreEqual(TextKey.AccountLinked, screen.MessageKey);
            var expected = new Dictionary<AccountOutcome, string>
            {
                [AccountOutcome.Offline] = TextKey.AccountOffline,
                [AccountOutcome.Unavailable] = TextKey.AccountUnavailable,
                [AccountOutcome.AlreadyLinked] = TextKey.AccountAlreadyLinked,
                [AccountOutcome.Failed] = TextKey.AccountFailed,
                [AccountOutcome.Cancelled] = null,
            };
            foreach (KeyValuePair<AccountOutcome, string> pair in expected)
            {
                service.Outcome = pair.Key;
                screen.LinkAsync(AccountProvider.Google, default).Wait();
                Assert.AreEqual(pair.Value, screen.MessageKey, pair.Key.ToString());
            }

            service.Outcome = AccountOutcome.Failed;
            screen.ExportAsync(default).Wait();
            Assert.AreEqual("/data/unbot-export.json", screen.ExportLocation, "un échec garde l'emplacement précédent");
        }

        [Test]
        public void One_operation_at_a_time()
        {
            var service = new FakeAccount { Pending = new TaskCompletionSource<AccountOutcome>() };
            var screen = new AccountScreen(service);
            Task link = screen.LinkAsync(AccountProvider.Apple, default);
            Assert.IsTrue(screen.IsBusy);
            screen.ExportAsync(default).Wait();
            screen.ArmDeletion();
            screen.ConfirmDeletionAsync(default).Wait();
            CollectionAssert.AreEqual(new[] { "link Apple" }, service.Calls);
            service.Pending.SetResult(AccountOutcome.Done);
            link.Wait();
            Assert.IsFalse(screen.IsBusy);
            screen.ConfirmDeletionAsync(default).Wait();
            Assert.AreEqual("delete", service.Calls[1], "l'armement survit à une opération en cours");
        }
    }
}
