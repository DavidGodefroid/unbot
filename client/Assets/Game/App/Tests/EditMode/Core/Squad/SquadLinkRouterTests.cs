using System.Collections.Generic;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Liens profonds d'escouade : rien avant le consentement (ADR 0009), jamais de
    /// <c>rpc_join_squad</c> pour une resynchronisation (ADR 0011, point 6).</summary>
    public sealed class SquadLinkRouterTests
    {
        private const string Match = "0f8fad5b-d9cb-469f-a165-70867728950e.unbot1";
        private const string Token = "AbC-123_xyz";

        [Test]
        public void A_join_link_waits_for_consent_then_requests_the_join_once()
        {
            var target = new FakeTarget();
            var router = new SquadLinkRouter(new FakeDecoder());
            Assert.AreEqual(SquadLinkStatus.Valid, router.Offer(JoinUrl(Token)));

            Assert.AreEqual(SquadLinkOutcome.Pending, router.Update(false, target), "avant le consentement : rien");
            Assert.AreEqual(SquadLinkOutcome.Pending, router.Update(true, null), "écran Escouade pas prêt : rien");
            Assert.IsEmpty(target.Calls);

            Assert.AreEqual(SquadLinkOutcome.JoinRequested, router.Update(true, target));
            CollectionAssert.AreEqual(new[] { "join " + Match + " " + Token }, target.Calls);
            Assert.AreEqual(SquadLinkOutcome.None, router.Update(true, target), "un lien ne sert qu'une fois");
            Assert.AreEqual(1, target.Calls.Count);
        }

        [Test]
        public void A_resync_link_never_joins_and_is_refused_outside_the_match()
        {
            var target = new FakeTarget();
            var router = new SquadLinkRouter(new FakeDecoder());
            router.Offer(ResyncUrl());
            Assert.AreEqual(SquadLinkOutcome.ResyncRefused, router.Update(true, target), "hors escouade");

            target.MatchId = "11111111-2222-3333-4444-555555555555.unbot1";
            target.Member = true;
            router.Offer(ResyncUrl());
            Assert.AreEqual(SquadLinkOutcome.ResyncRefused, router.Update(true, target), "autre match");

            target.MatchId = Match;
            target.Member = false;
            router.Offer(ResyncUrl());
            Assert.AreEqual(SquadLinkOutcome.ResyncWhileReconnecting, router.Update(true, target), "membre en reprise de connexion : ni refus ni resynchronisation");
            Assert.IsEmpty(target.Calls);

            target.Member = true;
            router.Offer(ResyncUrl());
            Assert.AreEqual(SquadLinkOutcome.Resynced, router.Update(true, target));
            CollectionAssert.AreEqual(new[] { "resync" }, target.Calls);
        }

        [Test]
        public void A_join_link_of_the_current_match_does_not_spend_the_token()
        {
            var target = new FakeTarget { MatchId = Match, Member = true };
            var router = new SquadLinkRouter(new FakeDecoder());
            router.Offer(JoinUrl(Token));
            Assert.AreEqual(SquadLinkOutcome.AlreadyMember, router.Update(true, target));
            Assert.IsEmpty(target.Calls);
        }

        [Test]
        public void Only_the_latest_link_is_kept_and_a_repeated_launch_url_is_ignored()
        {
            var target = new FakeTarget();
            var router = new SquadLinkRouter(new FakeDecoder());
            router.Offer(JoinUrl("first"));
            router.Offer(JoinUrl("second"));
            router.Offer("  " + JoinUrl("second") + "\n");
            router.Update(true, target);
            CollectionAssert.AreEqual(new[] { "join " + Match + " second" }, target.Calls);
        }

        [Test]
        public void Invalid_and_foreign_links_are_reported_without_any_call()
        {
            var target = new FakeTarget();
            var router = new SquadLinkRouter(new FakeDecoder());
            Assert.AreEqual(SquadLinkStatus.Foreign, router.Offer("https://example.org/"));
            Assert.AreEqual(SquadLinkOutcome.None, router.LastOutcome, "un lien étranger ne laisse pas de message");
            Assert.AreEqual(SquadLinkStatus.Malformed, router.Offer("unbot://squad/1/oops"));
            Assert.AreEqual(SquadLinkOutcome.Invalid, router.LastOutcome);
            Assert.AreEqual(SquadLinkStatus.UnsupportedVersion, router.Offer("unbot://squad/2/" + Match + "/" + Token));
            Assert.AreEqual(SquadLinkStatus.UnsupportedVersion, router.LastStatus);
            Assert.AreEqual(SquadLinkStatus.Valid, router.Offer(null));
            Assert.AreEqual(SquadLinkOutcome.None, router.Update(true, target));
            Assert.IsEmpty(target.Calls);
        }

        [Test]
        public void A_valid_link_replaces_a_pending_one_even_after_an_invalid_one()
        {
            var target = new FakeTarget();
            var router = new SquadLinkRouter(new FakeDecoder());
            router.Offer(JoinUrl(Token));
            router.Offer("unbot://squad/1/oops");
            Assert.IsTrue(router.HasPending, "un lien mal saisi n'efface pas le lien valide reçu avant");
            Assert.AreEqual(SquadLinkOutcome.JoinRequested, router.Update(true, target));
        }

        internal static string JoinUrl(string token) => "unbot://squad/1/" + Match + "/" + token;

        internal static string ResyncUrl() => "unbot://squad/1/" + Match + "/resync";

        /// <summary>Le format de l'ADR 0011, en plus simple que <c>QrPayload</c> (testé dans <c>Game.AR</c>).</summary>
        internal sealed class FakeDecoder : ISquadLinkDecoder
        {
            public SquadLinkStatus TryDecode(string url, out SquadLink link)
            {
                link = default;
                if (!url.StartsWith("unbot://squad/", System.StringComparison.Ordinal))
                {
                    return SquadLinkStatus.Foreign;
                }

                string[] parts = url.Substring("unbot://squad/".Length).Split('/');
                if (parts[0] != "1")
                {
                    return SquadLinkStatus.UnsupportedVersion;
                }

                if (parts.Length != 3 || parts[1].Length < 36)
                {
                    return SquadLinkStatus.Malformed;
                }

                link = parts[2] == "resync" ? new SquadLink(SquadLinkKind.Resync, parts[1], null) : new SquadLink(SquadLinkKind.Join, parts[1], parts[2]);
                return SquadLinkStatus.Valid;
            }
        }

        internal sealed class FakeTarget : ISquadLinkTarget
        {
            public List<string> Calls { get; } = new List<string>();

            public string MatchId { get; set; } = string.Empty;

            public bool Member { get; set; }

            public string CurrentMatchId => MatchId;

            public bool IsConnectedMember => Member;

            public void JoinWithToken(string matchId, string joinToken) => Calls.Add("join " + matchId + " " + joinToken);

            public void Resync() => Calls.Add("resync");
        }
    }
}
