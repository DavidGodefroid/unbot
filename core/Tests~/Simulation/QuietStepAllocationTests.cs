using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Source des allocations sur des pas sans événement (relecture de clôture de M1 : jusqu'à 1 608
    /// octets). Mesure de <see cref="GameSimulation"/> seule : ce qu'allouent la géométrie et le backend
    /// pendant leurs appels est compté à part. Résultat : un <see cref="FakeBackend"/> compose la
    /// rencontre pendant l'appel, donc dans <c>Step</c> (de 0,9 à 1,3 ko) ; la simulation n'alloue, sur
    /// un pas sans événement, que la demande elle-même (<see cref="EncounterRequest"/>), et, pendant les
    /// premiers groupes, la croissance ponctuelle de ses tampons.
    /// </summary>
    public class QuietStepAllocationTests
    {
        /// <summary>Une <see cref="EncounterRequest"/> : en-tête, une référence, trois champs simples.</summary>
        private const long RequestBytes = 64;

        private readonly ITestOutputHelper _output;

        public QuietStepAllocationTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static long Now() => GC.GetAllocatedBytesForCurrentThread();

        /// <summary>Compte à part ce qu'alloue l'extérieur de la simulation.</summary>
        private sealed class Meter
        {
            public long Outside { get; set; }
        }

        private sealed class MeteredGeometry : IWorldGeometry
        {
            private readonly IWorldGeometry _inner;
            private readonly Meter _meter;

            public MeteredGeometry(IWorldGeometry inner, Meter meter)
            {
                _inner = inner;
                _meter = meter;
            }

            public float PlayableArea
            {
                get
                {
                    long before = Now();
                    float area = _inner.PlayableArea;
                    _meter.Outside += Now() - before;
                    return area;
                }
            }

            public float DetectedFloorArea
            {
                get
                {
                    long before = Now();
                    float area = _inner.DetectedFloorArea;
                    _meter.Outside += Now() - before;
                    return area;
                }
            }

            public float NavCellSize => _inner.NavCellSize;

            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
            {
                long before = Now();
                bool result = _inner.Raycast(origin, direction, maxDistance, out hit);
                _meter.Outside += Now() - before;
                return result;
            }

            public bool IsLineClear(Vector3 a, Vector3 b)
            {
                long before = Now();
                bool result = _inner.IsLineClear(a, b);
                _meter.Outside += Now() - before;
                return result;
            }

            public bool IsOccupied(Vector3 position)
            {
                long before = Now();
                bool result = _inner.IsOccupied(position);
                _meter.Outside += Now() - before;
                return result;
            }

            public bool IsWalkable(Vector3 position)
            {
                long before = Now();
                bool result = _inner.IsWalkable(position);
                _meter.Outside += Now() - before;
                return result;
            }

            public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
            {
                long before = Now();
                int count = _inner.FindSpawnPoints(query, results);
                _meter.Outside += Now() - before;
                return count;
            }

            public int FindCoverPoints(in CoverQuery query, IList<Vector3> results)
            {
                long before = Now();
                int count = _inner.FindCoverPoints(query, results);
                _meter.Outside += Now() - before;
                return count;
            }
        }

        private sealed class MeteredBackend : IBackend
        {
            private readonly IBackend _inner;
            private readonly Meter _meter;

            public MeteredBackend(IBackend inner, Meter meter)
            {
                _inner = inner;
                _meter = meter;
            }

            public long BackendBytes { get; private set; }

            public bool IsOnline => _inner.IsOnline;

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => _inner.GetProfileAsync(cancellationToken);

            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken)
            {
                long before = Now();
                Task<BackendResult<CellInfo>> task = _inner.EnterCellAsync(cell, cancellationToken);
                Count(before);
                return task;
            }

            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken)
            {
                long before = Now();
                Task<BackendResult<Encounter>> task = _inner.RequestEncounterAsync(request, cancellationToken);
                Count(before);
                return task;
            }

            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken)
            {
                long before = Now();
                Task<BackendResult<EncounterReward>> task = _inner.CompleteEncounterAsync(summary, cancellationToken);
                Count(before);
                return task;
            }

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => _inner.CreateSquadAsync(cell, cancellationToken);

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => _inner.JoinSquadAsync(joinToken, cancellationToken);

            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken)
            {
                return _inner.GetLeaderboardAsync(kind, cursor, cancellationToken);
            }

            private void Count(long before)
            {
                long bytes = Now() - before;
                _meter.Outside += bytes;
                BackendBytes = Math.Max(BackendBytes, bytes);
            }
        }

        private readonly struct Measure
        {
            public Measure(long simulation, int requests, bool events, int groups)
            {
                Simulation = simulation;
                Requests = requests;
                Events = events;
                Groups = groups;
            }

            public long Simulation { get; }

            public int Requests { get; }

            public bool Events { get; }

            public int Groups { get; }
        }

        /// <summary>Cinq minutes dans la rue, graine 163 ; octets alloués par la simulation seule à chaque pas.</summary>
        private static List<Measure> StreetGame(out long worstBackendCall)
        {
            var meter = new Meter();
            FakeWorldGeometry street = FakeWorldGeometry.Street();
            var pose = new FakePlayerPose(street.PlayerPosition);
            street.Follow(pose);
            var fake = new FakeBackend(SimWorld.Config, 1163);
            var backend = new MeteredBackend(fake, meter);
            var sim = new GameSimulation(SimWorld.Config, new MeteredGeometry(street, meter), pose, 163, backend);
            var player = new SimulatedPlayer(sim, pose, street, SimWorld.Config, 2163);
            var measures = new List<Measure>(SimWorld.Steps(300));
            int groups = 0;
            while (measures.Count < SimWorld.Steps(300))
            {
                PlayerInput input = player.Next();
                fake.AdvanceStep();
                int requests = fake.EncounterRequests;
                meter.Outside = 0;
                long before = Now();
                sim.Step(input);
                long simulation = Now() - before - meter.Outside;
                foreach (GameEvent e in sim.Events)
                {
                    groups += e.Kind == GameEventKind.GroupStarted ? 1 : 0;
                }

                measures.Add(new Measure(simulation, fake.EncounterRequests - requests, sim.Events.Count > 0, groups));
                sim.ClearEvents();
            }

            worstBackendCall = backend.BackendBytes;
            return measures;
        }

        [Fact]
        public void A_step_without_event_allocates_nothing_but_the_request_it_sends_once_the_buffers_have_grown()
        {
            List<Measure> first = StreetGame(out long backendCall);
            List<Measure> second = StreetGame(out _);
            int quiet = 0;
            int requests = 0;
            for (int i = 0; i < first.Count; i++)
            {
                long bytes = Math.Min(first[i].Simulation, second[i].Simulation);
                if (first[i].Events || first[i].Groups < 4)
                {
                    continue;
                }

                quiet++;
                requests += first[i].Requests;
                long allowed = first[i].Requests * RequestBytes;
                Assert.True(bytes <= allowed, $"pas {i} sans événement : {bytes} octets alloués par la simulation ({first[i].Requests} demande)");
            }

            _output.WriteLine($"{quiet} pas sans événement mesurés, {requests} demandes ; pire appel au FakeBackend : {backendCall} octets");
            Assert.True(quiet > 3000);
            Assert.True(requests >= 1);

            // La source des ko relevés : le serveur simulé, qui compose la rencontre pendant l'appel.
            Assert.True(backendCall > 800, $"{backendCall} octets");
        }
    }
}
