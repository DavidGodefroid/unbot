using System;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// L'écran Escouade suit l'hôte désigné par le serveur (ADR 0015, point 3) : promu après une
    /// migration, un membre aligné affiche les codes avec un jeton obtenu par <c>rpc_create_squad</c> ;
    /// l'ancien créateur, revenu sans être l'hôte, n'affiche plus de code d'entrée. Pseudonymes des
    /// sièges (point 1), messages des liens qui ne peuvent pas servir maintenant.
    /// </summary>
    public sealed class SquadMigrationTests
    {
        [Test]
        public void A_member_promoted_by_a_migration_takes_the_codes_with_a_token_of_the_same_match()
        {
            var (screen, backend, _) = SquadJoinTests.Aligned();
            bool? hostRole = null;
            screen.HostRoleChanged += local => hostRole = local;
            screen.Cell = () => "891f1d48a37ffff";
            int calls = backend.Calls.Count;

            screen.SetSeats(new[] { SquadScreenTests.Seat(1, false, true), SquadScreenTests.Seat(2, true, false) });
            Assert.AreEqual(SquadPhase.Aligned, screen.Phase, "l'hôte d'origine est toujours là");
            Assert.IsNull(hostRole);

            screen.SetSeats(new[] { new SquadSeatRow(1, false, false, false), SquadScreenTests.Seat(2, true, true) });
            Assert.AreEqual(SquadPhase.Hosting, screen.Phase);
            Assert.AreEqual(true, hostRole);
            Assert.AreEqual(string.Empty, screen.QrMatchId, "pas de code avant le jeton");
            screen.Update(true, false, SquadScreenTests.T0);
            Assert.AreEqual(calls + 1, backend.Calls.Count);
            Assert.AreEqual("create 891f1d48a37ffff", backend.Calls[calls], "même RPC, même match (ADR 0008, point 8), cellule connue");
            backend.Reply(SquadScreenTests.Ticket("tok9"));
            Assert.AreEqual("tok9", screen.QrToken);
            Assert.AreEqual(SquadScreenTests.Match, screen.QrMatchId);
            Assert.AreEqual(TextKey.SquadShowCode, screen.StatusKey);
            screen.Resync();
            Assert.IsTrue(screen.ShowsResyncCode, "le nouvel hôte affiche aussi le code de resynchronisation");
        }

        [Test]
        public void The_creator_back_after_a_migration_stops_showing_its_join_code()
        {
            var (screen, _, _) = SquadScreenTests.Hosting();
            bool? hostRole = null;
            screen.HostRoleChanged += local => hostRole = local;
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(2, false, false) });
            Assert.AreEqual(SquadPhase.Hosting, screen.Phase);

            screen.SetSeats(new[] { new SquadSeatRow(1, true, false, true), new SquadSeatRow(2, false, false, true) });
            Assert.AreEqual(SquadPhase.Hosting, screen.Phase, "hôte inconnu pendant une reprise : rien ne change");

            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, false), SquadScreenTests.Seat(2, false, true) });
            Assert.AreEqual(SquadPhase.Aligned, screen.Phase, "membre : son repère reste celui de l'escouade");
            Assert.AreEqual(false, hostRole);
            Assert.AreEqual(string.Empty, screen.QrMatchId, "plus de code d'entrée");
            Assert.AreEqual(string.Empty, screen.QrToken);
            Assert.IsFalse(screen.ShowsResyncCode);
            Assert.AreEqual(TextKey.SquadAlignDone, screen.StatusKey);
        }

        [Test]
        public void A_promotion_before_the_alignment_waits_for_it()
        {
            var (screen, _, _) = SquadJoinTests.Joined();
            screen.SetSeats(new[] { SquadScreenTests.Seat(2, true, true) });
            Assert.AreEqual(SquadPhase.Aligning, screen.Phase, "sans repère d'escouade, aucun code ne vaut");
            screen.SetAlignStep(SquadAlignStep.Aligned);
            screen.SetSeats(new[] { SquadScreenTests.Seat(2, true, true) });
            Assert.AreEqual(SquadPhase.Hosting, screen.Phase);
            Assert.AreEqual(string.Empty, screen.MessageKey, "aligné à temps : la consigne de quitter s'en va");
        }

        [Test]
        public void A_member_promoted_before_its_alignment_shows_no_code_and_is_told_to_leave()
        {
            var (screen, _, _) = SquadJoinTests.Joined();
            bool? hostRole = null;
            screen.HostRoleChanged += local => hostRole = local;
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, false, false), SquadScreenTests.Seat(2, true, false) });
            Assert.AreEqual(string.Empty, screen.MessageKey, "membre qui s'aligne : pas de consigne");

            screen.SetSeats(new[] { new SquadSeatRow(1, false, false, false), SquadScreenTests.Seat(2, true, true) });
            Assert.AreEqual(TextKey.SquadHostUnaligned, screen.MessageKey);
            Assert.AreEqual(SquadPhase.Aligning, screen.Phase);
            Assert.AreEqual(string.Empty, screen.QrMatchId, "aucun code sans repère d'escouade");
            Assert.IsNull(hostRole, "ni code ni colocalisation d'hôte démarrés");

            screen.SetSeats(new[] { SquadScreenTests.Seat(1, false, true), SquadScreenTests.Seat(2, true, false) });
            Assert.AreEqual(string.Empty, screen.MessageKey, "plus hôte : la consigne s'en va");
        }

        [Test]
        public void Members_are_named_by_their_pseudonym_or_by_their_seat()
        {
            var texts = new TextTable(Language.French);
            Assert.AreEqual("Robin (vous) · hôte", SquadScreen.SeatText(texts, new SquadSeatRow(1, true, true, true, "Robin")));
            Assert.AreEqual("Joueur 2 · déconnecté", SquadScreen.SeatText(texts, new SquadSeatRow(2, false, false, false, string.Empty)));
            Assert.AreEqual("Joueur 3", SquadScreen.SeatText(texts, new SquadSeatRow(3, false, false, true, null)));

            var (screen, _, _) = SquadScreenTests.Hosting();
            screen.SetSeats(new[] { new SquadSeatRow(1, true, true, true, "Robin") });
            int version = screen.Version;
            screen.SetSeats(new[] { new SquadSeatRow(1, true, true, true, "Camille") });
            Assert.AreNotEqual(version, screen.Version, "un pseudonyme reçu refait l'écran");
            Assert.AreEqual("Camille", screen.Seats[0].DisplayName);
        }

        [Test]
        public void A_join_link_while_busy_or_in_another_squad_says_why()
        {
            var (screen, backend, _) = SquadScreenTests.Rig();
            Task join = screen.JoinAsync("m1", "tok1", default);
            int calls = backend.Calls.Count;
            _ = screen.JoinAsync("m2", "tok2", default);
            Assert.AreEqual(TextKey.SquadEntryInProgress, screen.MessageKey);
            Assert.AreEqual(calls, backend.Calls.Count, "le second lien n'appelle rien");
            backend.Reply(BackendResult<SquadTicket>.Failure(BackendErrorCode.Offline, "x"));
            join.Wait();

            var (hosting, _, _) = SquadScreenTests.Hosting();
            _ = hosting.JoinAsync("other", "tok3", default);
            Assert.AreEqual(TextKey.SquadLeaveFirst, hosting.MessageKey);
            Assert.AreEqual(SquadPhase.Hosting, hosting.Phase);
        }

        [Test]
        public void A_resync_link_never_toggles_the_host_code()
        {
            var (screen, _, _) = SquadScreenTests.Hosting();
            screen.ResyncFromLink();
            Assert.IsFalse(screen.ShowsResyncCode);
            Assert.AreEqual(TextKey.SquadHostResyncLink, screen.MessageKey);

            var (guest, _, _) = SquadJoinTests.Aligned();
            int requested = 0;
            guest.AlignmentRequested += () => requested++;
            guest.ResyncFromLink();
            Assert.AreEqual(1, requested);
            Assert.AreEqual(SquadPhase.Aligning, guest.Phase);
        }

        [Test]
        public void A_resync_link_of_this_squad_during_a_reconnection_says_to_wait()
        {
            Assert.AreEqual(TextKey.SquadResyncReconnecting, SquadScreen.LinkMessageKey(false, true, true));
            Assert.AreEqual(TextKey.SquadResyncRefused, SquadScreen.LinkMessageKey(false, true, false));
        }

        [Test]
        public void Every_new_text_has_both_languages()
        {
            foreach (string key in new[] { TextKey.SquadEntryInProgress, TextKey.SquadLeaveFirst, TextKey.SquadHostResyncLink, TextKey.SquadResyncReconnecting, TextKey.SquadOffline })
            {
                Assert.IsNotEmpty(new TextTable(Language.French).Require(key), key);
                Assert.IsNotEmpty(new TextTable(Language.English).Require(key), key);
            }
        }
    }
}
