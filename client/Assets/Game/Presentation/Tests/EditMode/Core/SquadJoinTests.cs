using System.Collections.Generic;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Écran Escouade de l'invité : entrée par lien, alignement, resynchronisation, saisie du lien.</summary>
    public sealed class SquadJoinTests
    {
        [Test]
        public void Joining_by_link_spends_the_token_enters_and_starts_the_alignment()
        {
            var (screen, backend, entry) = SquadScreenTests.Rig();
            int alignments = 0;
            screen.AlignmentRequested += () => alignments++;
            Task join = screen.JoinAsync(SquadScreenTests.Match, "tok9", default);
            Assert.AreEqual(SquadPhase.Joining, screen.Phase);
            Assert.AreEqual(TextKey.SquadJoining, screen.StatusKey);
            Assert.AreEqual("join tok9", backend.Calls[0]);
            backend.Reply(BackendResult<SquadTicket>.Success(new SquadTicket { MatchId = SquadScreenTests.Match }));
            entry.Reply(true);
            join.Wait();
            Assert.AreEqual("enter " + SquadScreenTests.Match + " guest", entry.Calls[0]);
            Assert.AreEqual(SquadPhase.Aligning, screen.Phase);
            Assert.AreEqual(1, alignments);
            Assert.AreEqual(string.Empty, screen.QrMatchId, "un invité n'affiche pas de code");

            Step(screen, SquadAlignStep.WaitingForCode, SquadPhase.Aligning, TextKey.SquadAlignAim);
            Step(screen, SquadAlignStep.WaitingForStillHost, SquadPhase.Aligning, TextKey.SquadAlignHostMoving);
            Step(screen, SquadAlignStep.Observing, SquadPhase.Aligning, TextKey.SquadAlignObserving);
            Step(screen, SquadAlignStep.TimedOut, SquadPhase.Aligning, TextKey.SquadAlignFailed);
            Step(screen, SquadAlignStep.Aligned, SquadPhase.Aligned, TextKey.SquadAlignDone);

            screen.Resync();
            Assert.AreEqual(SquadPhase.Aligning, screen.Phase);
            Assert.AreEqual(SquadAlignStep.WaitingForCode, screen.AlignStep);
            Assert.AreEqual(2, alignments, "« resynchroniser » relance l'alignement");
            Assert.AreEqual(1, backend.Calls.Count, "sans aucun RPC");
        }

        [TestCase(BackendErrorCode.SquadFull, TextKey.SquadFull)]
        [TestCase(BackendErrorCode.Expired, TextKey.SquadTokenSpent)]
        [TestCase(BackendErrorCode.NotFound, TextKey.SquadTokenSpent)]
        [TestCase(BackendErrorCode.Offline, TextKey.SquadServerUnreachable)]
        public void A_refused_join_shows_why_and_never_enters(BackendErrorCode error, string key)
        {
            var (screen, backend, entry) = SquadScreenTests.Rig();
            Task join = screen.JoinAsync(SquadScreenTests.Match, "tok9", default);
            backend.Reply(BackendResult<SquadTicket>.Failure(error, "x"));
            join.Wait();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase);
            Assert.AreEqual(key, screen.MessageKey);
            Assert.IsEmpty(entry.Calls);
        }

        [Test]
        public void Leaving_during_a_join_drops_the_late_answers_and_leaves_the_match_entered_late()
        {
            var (screen, backend, entry) = SquadScreenTests.Rig();
            int left = 0;
            screen.Left += () => left++;
            Task join = screen.JoinAsync(SquadScreenTests.Match, "tok9", default);
            backend.Reply(BackendResult<SquadTicket>.Success(new SquadTicket { MatchId = SquadScreenTests.Match }));
            screen.LeaveAsync(default).Wait();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase);
            Assert.AreEqual(1, left);
            Assert.AreEqual(1, entry.Calls.Count, "pas encore entré : pas de sortie");
            entry.Reply(true);
            join.Wait();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase, "réponse tardive ignorée");
            Assert.AreEqual("leave", entry.Calls[1], "entré trop tard : ressort aussitôt");
        }
        [Test]
        public void A_link_can_be_typed_when_the_camera_cannot_read_qr_codes()
        {
            var (screen, _, _) = SquadScreenTests.Rig();
            var links = new List<string>();
            screen.LinkEntered += links.Add;
            screen.SubmitLink("unbot://squad/1/x/y");
            Assert.IsEmpty(links, "champ fermé : rien");
            screen.OpenLinkEntry();
            Assert.IsTrue(screen.EnteringLink);
            screen.SubmitLink("   ");
            Assert.IsEmpty(links);
            screen.SubmitLink("  unbot://squad/1/x/y \n");
            CollectionAssert.AreEqual(new[] { "unbot://squad/1/x/y" }, links);
            Assert.IsFalse(screen.EnteringLink);
            screen.OpenLinkEntry();
            screen.CloseLinkEntry();
            Assert.IsFalse(screen.EnteringLink);
            Assert.AreEqual(TextKey.SquadJoinHint, screen.StatusKey);

            var (hosting, _, _) = SquadScreenTests.Hosting();
            hosting.OpenLinkEntry();
            Assert.IsFalse(hosting.EnteringLink, "déjà en escouade : pas de saisie");
        }

        [Test]
        public void Link_messages_name_the_reason()
        {
            Assert.AreEqual(TextKey.SquadResyncRefused, SquadScreen.LinkMessageKey(false, true));
            Assert.AreEqual(TextKey.SquadLinkOutdated, SquadScreen.LinkMessageKey(true, false));
            Assert.AreEqual(TextKey.SquadLinkInvalid, SquadScreen.LinkMessageKey(false, false));
            var (screen, _, _) = SquadScreenTests.Rig();
            screen.ShowMessage(TextKey.SquadLinkInvalid);
            Assert.AreEqual(TextKey.SquadLinkInvalid, screen.MessageKey);
        }

        /// <summary>Un invité entré dans le match, en cours d'alignement.</summary>
        internal static (SquadScreen, SquadScreenTests.SquadBackend, SquadScreenTests.Entry) Joined()
        {
            var (screen, backend, entry) = SquadScreenTests.Rig();
            Task join = screen.JoinAsync(SquadScreenTests.Match, "tok9", default);
            backend.Reply(BackendResult<SquadTicket>.Success(new SquadTicket { MatchId = SquadScreenTests.Match }));
            entry.Reply(true);
            join.Wait();
            Assert.AreEqual(SquadPhase.Aligning, screen.Phase);
            return (screen, backend, entry);
        }

        /// <summary>Un invité aligné.</summary>
        internal static (SquadScreen, SquadScreenTests.SquadBackend, SquadScreenTests.Entry) Aligned()
        {
            var rig = Joined();
            rig.Item1.SetAlignStep(SquadAlignStep.Aligned);
            Assert.AreEqual(SquadPhase.Aligned, rig.Item1.Phase);
            return rig;
        }

        private static void Step(SquadScreen screen, SquadAlignStep step, SquadPhase phase, string key)
        {
            screen.SetAlignStep(step);
            Assert.AreEqual(phase, screen.Phase, step.ToString());
            Assert.AreEqual(key, screen.StatusKey, step.ToString());
        }
    }
}
