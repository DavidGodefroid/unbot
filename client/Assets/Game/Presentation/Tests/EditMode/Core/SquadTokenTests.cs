using System;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Jeton d'entrée de l'hôte : un par joueur, renouvelé avant expiration (ADR 0008 point 8, ADR 0011 point 2).</summary>
    public sealed class SquadTokenTests
    {
        [Test]
        public void Each_new_member_spends_the_token_and_the_host_gets_a_new_one()
        {
            var (screen, backend, _) = SquadScreenTests.Hosting();
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true) });
            screen.Update(true, false, SquadScreenTests.T0);
            Assert.AreEqual(1, backend.Calls.Count);

            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(2, false, false) });
            Assert.AreEqual(string.Empty, screen.QrToken, "le code affiché a servi");
            Assert.IsTrue(screen.ShowsResyncCode, "l'entrant s'aligne sur le code de resynchronisation");
            Assert.AreEqual(SquadScreenTests.Match, screen.QrMatchId);
            Assert.AreEqual(TextKey.SquadNextPlayerCode, screen.HostCodeButtonKey);
            int shown = screen.Version;
            screen.Resync();
            Assert.AreNotEqual(shown, screen.Version, "l'écran est refait");
            Assert.AreEqual(string.Empty, screen.QrMatchId, "code du joueur suivant pas encore reçu : pas de QR");
            screen.Update(true, false, SquadScreenTests.T0);
            Assert.AreEqual(TextKey.SquadNewCode, screen.StatusKey);
            Assert.AreEqual("create ", backend.Calls[1], "même RPC, même match (ADR 0008, point 8)");
            screen.Update(true, false, SquadScreenTests.T0.AddSeconds(5));
            Assert.AreEqual(2, backend.Calls.Count, "un seul renouvellement à la fois");
            backend.Reply(SquadScreenTests.Ticket("tok2"));
            Assert.AreEqual("tok2", screen.QrToken);
            Assert.AreEqual(SquadScreenTests.Match, screen.QrMatchId);
            Assert.AreEqual(TextKey.SquadShowCode, screen.StatusKey);
            Assert.AreEqual(TextKey.SquadResync, screen.HostCodeButtonKey);
        }

        [Test]
        public void A_failed_renewal_is_retried_after_a_delay()
        {
            var (screen, backend, _) = SquadScreenTests.Hosting();
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(2, false, false) });
            screen.Update(true, false, SquadScreenTests.T0);
            backend.Reply(BackendResult<SquadTicket>.Failure(BackendErrorCode.Offline, "x"));
            screen.Update(true, false, SquadScreenTests.T0.AddSeconds(1));
            Assert.AreEqual(2, backend.Calls.Count);
            screen.Update(true, false, SquadScreenTests.T0.AddSeconds(SquadScreen.TokenRetrySeconds));
            Assert.AreEqual(3, backend.Calls.Count);
        }

        [Test]
        public void A_failed_renewal_before_expiry_is_not_retried_every_frame_and_an_expired_code_is_withdrawn()
        {
            var (screen, backend, _) = SquadScreenTests.Hosting();
            DateTimeOffset expiry = SquadScreenTests.T0.AddMinutes(2);
            DateTimeOffset due = expiry.AddSeconds(-SquadScreen.TokenRefreshMarginSeconds);
            screen.Update(true, false, due);
            Assert.AreEqual(2, backend.Calls.Count);
            backend.Reply(BackendResult<SquadTicket>.Failure(BackendErrorCode.Offline, "x"));
            for (int frame = 1; frame < 30; frame++)
            {
                screen.Update(true, false, due.AddSeconds(frame / 30.0));
            }

            Assert.AreEqual(2, backend.Calls.Count, "un échec n'est pas réessayé à chaque image");
            Assert.AreEqual("tok1", screen.QrToken, "encore valable");
            screen.Update(true, false, due.AddSeconds(SquadScreen.TokenRetrySeconds));
            Assert.AreEqual(3, backend.Calls.Count, "réessayé après le délai");
            backend.Reply(BackendResult<SquadTicket>.Failure(BackendErrorCode.Offline, "x"));

            screen.Update(true, false, expiry);
            Assert.AreEqual(string.Empty, screen.QrToken, "un jeton expiré n'est plus affiché");
            Assert.AreEqual(string.Empty, screen.QrMatchId);
            Assert.AreEqual(TextKey.SquadNewCode, screen.StatusKey);
        }

        [Test]
        public void After_each_entry_the_resync_code_stays_until_the_host_asks_for_the_next_code()
        {
            var (screen, backend, _) = SquadScreenTests.Hosting();
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(2, false, false) });
            screen.Update(true, false, SquadScreenTests.T0);
            backend.Reply(SquadScreenTests.Ticket("tok2"));
            Assert.IsTrue(screen.ShowsResyncCode, "le jeton suivant arrive sans chasser le code de l'entrant (ADR 0015, point 2)");
            Assert.AreEqual(TextKey.SquadShowResyncCode, screen.StatusKey);
            Assert.AreEqual(SquadScreenTests.Match, screen.QrMatchId);

            screen.Resync();
            Assert.AreEqual("tok2", screen.QrToken);
            Assert.AreEqual(TextKey.SquadShowCode, screen.StatusKey);
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(2, false, false), SquadScreenTests.Seat(3, false, false) });
            Assert.IsTrue(screen.ShowsResyncCode, "de nouveau après la deuxième entrée");
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(3, false, false) });
            Assert.IsTrue(screen.ShowsResyncCode, "un départ ne change pas le code");
        }

        [Test]
        public void The_token_is_renewed_before_it_expires_and_not_while_disconnected()
        {
            var (screen, backend, _) = SquadScreenTests.Hosting();
            DateTimeOffset expiry = SquadScreenTests.T0.AddMinutes(2);
            screen.Update(true, false, expiry.AddSeconds(-SquadScreen.TokenRefreshMarginSeconds - 1));
            Assert.AreEqual(1, backend.Calls.Count);
            screen.Update(false, false, expiry);
            Assert.AreEqual(1, backend.Calls.Count, "en reprise : aucun appel");
            Assert.AreEqual(TextKey.SquadReconnecting, screen.StatusKey);
            screen.Update(true, false, expiry.AddSeconds(-SquadScreen.TokenRefreshMarginSeconds));
            Assert.AreEqual(2, backend.Calls.Count);
        }

        [Test]
        public void A_renewal_of_another_match_or_after_leaving_is_ignored()
        {
            var (screen, backend, _) = SquadScreenTests.Hosting();
            screen.SetSeats(new[] { SquadScreenTests.Seat(1, true, true), SquadScreenTests.Seat(2, false, false) });
            screen.Update(true, false, SquadScreenTests.T0);
            backend.Reply(BackendResult<SquadTicket>.Success(new SquadTicket { MatchId = "other", JoinToken = "bad" }));
            Assert.AreEqual(string.Empty, screen.QrToken);
        }
    }
}
