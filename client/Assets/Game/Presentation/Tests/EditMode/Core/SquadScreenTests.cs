using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Écran Escouade (annexe C, section 5, ADR 0011) : chaque transition.</summary>
    public sealed class SquadScreenTests
    {
        internal const string Match = "0f8fad5b-d9cb-469f-a165-70867728950e.unbot1";
        internal static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        [Test]
        public void Creating_a_squad_enters_as_creator_and_shows_the_join_code()
        {
            var (screen, backend, entry) = Rig();
            int hosting = 0;
            screen.HostingStarted += () => hosting++;
            Task create = screen.CreateAsync("891f1d48a37ffff", default);
            Assert.AreEqual(SquadPhase.Creating, screen.Phase);
            Assert.AreEqual(TextKey.SquadCreating, screen.StatusKey);
            Assert.AreEqual("create 891f1d48a37ffff", backend.Calls[0]);
            backend.Reply(Ticket("tok1"));
            Assert.AreEqual(SquadPhase.Creating, screen.Phase, "attend l'entrée dans le match");
            entry.Reply(true);
            create.Wait();

            Assert.AreEqual(SquadPhase.Hosting, screen.Phase);
            Assert.AreEqual("enter " + Match + " creator", entry.Calls[0]);
            Assert.AreEqual(Match, screen.QrMatchId);
            Assert.AreEqual("tok1", screen.QrToken);
            Assert.AreEqual(1, hosting);
            screen.Update(true, false, T0);
            Assert.AreEqual(TextKey.SquadShowCode, screen.StatusKey);
            screen.Update(true, true, T0);
            Assert.IsTrue(screen.AskToHoldStill);
            Assert.AreEqual(TextKey.SquadHoldStill, screen.StatusKey, "« ne bougez pas » tant que l'hôte bouge");
            Assert.AreEqual(1, backend.Calls.Count, "aucun nouveau jeton sans entrée ni expiration");
        }

        [TestCase(BackendErrorCode.Offline, TextKey.SquadServerUnreachable)]
        [TestCase(BackendErrorCode.InvalidArgument, TextKey.SquadLinkInvalid)]
        public void A_refused_creation_returns_to_idle_with_a_message(BackendErrorCode error, string key)
        {
            var (screen, backend, entry) = Rig();
            Task create = screen.CreateAsync(string.Empty, default);
            backend.Reply(BackendResult<SquadTicket>.Failure(error, "x"));
            create.Wait();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase);
            Assert.AreEqual(key, screen.MessageKey);
            Assert.IsEmpty(entry.Calls);
        }

        [Test]
        public void A_failed_match_entry_returns_to_idle()
        {
            var (screen, backend, entry) = Rig();
            Task create = screen.CreateAsync(string.Empty, default);
            backend.Reply(Ticket("tok1"));
            entry.Reply(false);
            create.Wait();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase);
            Assert.AreEqual(TextKey.SquadEntryFailed, screen.MessageKey);
            Assert.AreEqual(string.Empty, screen.QrMatchId);
        }

        [Test]
        public void The_host_resync_button_toggles_the_resync_code()
        {
            var (screen, _, _) = Hosting();
            screen.Update(true, false, T0);
            screen.Resync();
            Assert.IsTrue(screen.ShowsResyncCode);
            Assert.AreEqual(Match, screen.QrMatchId);
            Assert.AreEqual(TextKey.SquadShowResyncCode, screen.StatusKey);
            screen.Resync();
            Assert.IsFalse(screen.ShowsResyncCode);
        }


        [Test]
        public void Leaving_a_squad_leaves_the_match_and_returns_to_idle()
        {
            var (screen, _, entry) = Hosting();
            int left = 0;
            screen.Left += () => left++;
            screen.SetSeats(new[] { Seat(1, true, true) });
            screen.LeaveAsync(default).Wait();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase);
            Assert.AreEqual("leave", entry.Calls[1]);
            Assert.AreEqual(1, left);
            Assert.IsEmpty(screen.Seats);
            Assert.AreEqual(string.Empty, screen.MatchId);
        }

        [Test]
        public void After_thirty_seconds_without_connection_the_player_is_back_to_solo()
        {
            var (screen, _, entry) = Hosting();
            int left = 0;
            screen.Left += () => left++;
            screen.OnMatchEnded();
            Assert.AreEqual(SquadPhase.Idle, screen.Phase);
            Assert.AreEqual(TextKey.SquadReturnedToSolo, screen.MessageKey);
            Assert.AreEqual(1, left);
            Assert.AreEqual(1, entry.Calls.Count, "le transport a déjà rendu la place");
            screen.OnMatchEnded();
            Assert.AreEqual(1, left);
        }

        internal static SquadSeatRow Seat(uint seat, bool local, bool host) => new SquadSeatRow(seat, local, host, true);

        internal static BackendResult<SquadTicket> Ticket(string token) =>
            BackendResult<SquadTicket>.Success(new SquadTicket { MatchId = Match, JoinToken = token, JoinTokenExpiresAt = T0.AddMinutes(2) });

        internal static (SquadScreen, SquadBackend, Entry) Rig()
        {
            var backend = new SquadBackend();
            var entry = new Entry();
            return (new SquadScreen(backend, entry), backend, entry);
        }

        internal static (SquadScreen, SquadBackend, Entry) Hosting()
        {
            var (screen, backend, entry) = Rig();
            Task create = screen.CreateAsync(string.Empty, default);
            backend.Reply(Ticket("tok1"));
            entry.Reply(true);
            create.Wait();
            Assert.AreEqual(SquadPhase.Hosting, screen.Phase);
            return (screen, backend, entry);
        }

        /// <summary>RPC d'escouade répondus à la main, dans l'ordre.</summary>
        internal sealed class SquadBackend : IBackend
        {
            private readonly Queue<TaskCompletionSource<BackendResult<SquadTicket>>> _waiting = new Queue<TaskCompletionSource<BackendResult<SquadTicket>>>();

            public List<string> Calls { get; } = new List<string>();

            public bool IsOnline => true;

            public void Reply(BackendResult<SquadTicket> result) => _waiting.Dequeue().SetResult(result);

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Wait("create " + cell);

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Wait("join " + joinToken);

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => throw new NotSupportedException();

            private Task<BackendResult<SquadTicket>> Wait(string call)
            {
                Calls.Add(call);
                var reply = new TaskCompletionSource<BackendResult<SquadTicket>>();
                _waiting.Enqueue(reply);
                return reply.Task;
            }
        }

        internal sealed class Entry : ISquadMatchEntry
        {
            private readonly Queue<TaskCompletionSource<bool>> _waiting = new Queue<TaskCompletionSource<bool>>();

            public List<string> Calls { get; } = new List<string>();

            public void Reply(bool entered) => _waiting.Dequeue().SetResult(entered);

            public Task<bool> EnterAsync(string matchId, bool creator, CancellationToken cancellationToken)
            {
                Calls.Add("enter " + matchId + (creator ? " creator" : " guest"));
                var reply = new TaskCompletionSource<bool>();
                _waiting.Enqueue(reply);
                return reply.Task;
            }

            public Task LeaveAsync(CancellationToken cancellationToken)
            {
                Calls.Add("leave");
                return Task.CompletedTask;
            }
        }
    }
}
