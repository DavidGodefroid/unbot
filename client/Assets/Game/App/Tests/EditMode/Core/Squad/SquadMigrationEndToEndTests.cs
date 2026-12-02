using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Presentation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Une migration de bout en bout côté écran (ADR 0015, point 3) : le transport désigne l'invité
    /// aligné comme hôte ; sa session prend la simulation des robots, ses sièges le disent à l'écran
    /// Escouade, qui demande un jeton par <c>rpc_create_squad</c> et affiche le code d'entrée.
    /// </summary>
    public sealed class SquadMigrationEndToEndTests
    {
        private const string Match = "0f8fad5b-d9cb-469f-a165-70867728950e.unbot1";

        [Test]
        public void An_aligned_guest_promoted_by_a_migration_simulates_the_robots_and_shows_a_join_code()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)), "u2");
            var backend = new Backend();
            var screen = new SquadScreen(backend, new Entry()) { Cell = () => "891f1d48a37ffff" };
            bool? hostRole = null;
            screen.HostRoleChanged += local => hostRole = local;
            Task join = screen.JoinAsync(Match, "tok1", default);
            backend.Reply(Match, string.Empty);
            join.Wait();
            screen.SetAlignStep(SquadAlignStep.Aligned);
            var rows = new List<SquadSeatRow>();

            rig.Arrive(new SquadRosterMessage
            {
                HostSeat = 1,
                Seats = new[] { new SeatAssignmentData { Seat = 1, UserId = "u1", Connected = true, DisplayName = "Robin" }, new SeatAssignmentData { Seat = 2, UserId = "u2", Connected = true, DisplayName = "Camille" } },
            });
            rig.Match.SetHost("u1");
            rig.Step(Standing());
            rig.Step(Standing());
            screen.SetSeats(SquadSeatRows.Build(rig.Match, rig.Session.State, rows));
            Assert.AreEqual(SquadPhase.Aligned, screen.Phase);
            Assert.AreEqual(("Robin", true, false), (rows[0].DisplayName, rows[0].IsHost, rows[0].IsLocal));
            Assert.AreEqual(("Camille", false, true), (rows[1].DisplayName, rows[1].IsHost, rows[1].IsLocal));

            rig.Match.Disconnected.Add(1);
            rig.Arrive(new HostMigrationMessage { NewHostSeat = 2, NewHostUserId = "u2" });
            rig.Match.SetHost("u2");
            rig.Step(Standing()); // HostChanged levé par Update, pris au pas suivant
            rig.Step(Standing());
            Assert.IsTrue(rig.Session.IsHost, "la session simule les robots");

            screen.SetSeats(SquadSeatRows.Build(rig.Match, rig.Session.State, rows));
            Assert.AreEqual(SquadPhase.Hosting, screen.Phase);
            Assert.AreEqual(true, hostRole, "Game.App démarre l'affichage du code");
            Assert.IsFalse(rows[0].Connected);
            screen.Update(true, false, DateTimeOffset.UtcNow);
            CollectionAssert.AreEqual(new[] { "join tok1", "create 891f1d48a37ffff" }, backend.Calls);
            backend.Reply(Match, "tok2");
            Assert.AreEqual(Match, screen.QrMatchId);
            Assert.AreEqual("tok2", screen.QrToken);
        }

        [Test]
        public void Before_any_session_the_rows_have_no_pseudonym()
        {
            var match = new FakeSquadMatch { LocalUserId = "u1" };
            match.Seats[1] = "u1";
            List<SquadSeatRow> rows = SquadSeatRows.Build(match, null, new List<SquadSeatRow> { default });
            Assert.AreEqual(1, rows.Count, "la liste est vidée d'abord");
            Assert.AreEqual((1u, true, string.Empty), (rows[0].Seat, rows[0].IsLocal, rows[0].DisplayName));
            Assert.IsEmpty(SquadSeatRows.Build(null, null, rows));
        }

        private sealed class Backend : IBackend
        {
            private readonly Queue<TaskCompletionSource<BackendResult<SquadTicket>>> _waiting = new Queue<TaskCompletionSource<BackendResult<SquadTicket>>>();

            public List<string> Calls { get; } = new List<string>();

            public bool IsOnline => true;

            public void Reply(string matchId, string token) => _waiting.Dequeue().SetResult(BackendResult<SquadTicket>.Success(
                new SquadTicket { MatchId = matchId, JoinToken = token, JoinTokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2) }));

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

        private sealed class Entry : ISquadMatchEntry
        {
            public Task<bool> EnterAsync(string matchId, bool creator, CancellationToken cancellationToken) => Task.FromResult(true);

            public Task LeaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }
}
