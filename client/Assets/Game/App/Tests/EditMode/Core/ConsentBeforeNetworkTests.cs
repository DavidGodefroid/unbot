using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>
    /// ADR 0009, point 1 : aucun appel réseau, authentification comprise, avant la fin de
    /// l'avertissement et des permissions. Le backend existe dès le début du test et compte chaque
    /// appel : une connexion lancée trop tôt, par qui que ce soit, se voit.
    /// </summary>
    public sealed class ConsentBeforeNetworkTests
    {
        /// <summary>Backend qui compte tous ses appels, et sa libération.</summary>
        private sealed class CountingBackend : IBackend, IDisposable
        {
            private readonly FakeBackend _inner;

            public CountingBackend(FakeBackendMode mode)
            {
                _inner = new FakeBackend(SessionRig.Balance, 11) { Mode = mode };
            }

            public int Calls { get; private set; }

            public bool Disposed { get; private set; }

            public bool IsOnline => Count(_inner.IsOnline);

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => Count(_inner.GetProfileAsync(cancellationToken));

            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => Count(_inner.EnterCellAsync(cell, cancellationToken));

            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken) => Count(_inner.RequestEncounterAsync(request, cancellationToken));

            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => Count(_inner.CompleteEncounterAsync(summary, cancellationToken));

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Count(_inner.CreateSquadAsync(cell, cancellationToken));

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Count(_inner.JoinSquadAsync(joinToken, cancellationToken));

            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => Count(_inner.GetLeaderboardAsync(kind, cursor, cancellationToken));

            public void Dispose() => Disposed = true;

            private T Count<T>(T result)
            {
                Calls++;
                return result;
            }
        }

        private static (AppFlow Flow, AppRuntime Runtime) Runtime(CountingBackend server, CountingBackend offline, ConnectionScreen connection)
        {
            var room = FakeWorldGeometry.LivingRoom();
            room.DetectedFloorArea = 20f;
            var pose = new FakePlayerPose(room.PlayerPosition);
            room.Follow(pose);
            var flow = new AppFlow(new AppFlowTests.MemoryStore(), "1.0.0");
            var runtime = new AppRuntime(flow, () => new SessionRig.FakeArWorld(room, pose), () => server,
                (consent, world, backend) => new GameSession(consent, SessionRig.Balance, world, backend, 1UL));
            runtime.UseConnection(connection, () => offline);
            return (flow, runtime);
        }

        [Test]
        public void No_backend_call_happens_before_the_warning_and_the_permissions_and_the_connection_starts_right_after()
        {
            var server = new CountingBackend(FakeBackendMode.Online);
            var offline = new CountingBackend(FakeBackendMode.Offline);
            var connection = new ConnectionScreen(new PresentationSettings());
            var (flow, runtime) = Runtime(server, offline, connection);
            void NoCall(string when)
            {
                for (int frame = 0; frame < 10; frame++)
                {
                    runtime.Update(1f);
                }

                Assert.AreEqual(0, server.Calls + offline.Calls, $"{when} : appel réseau avant le consentement");
                Assert.IsFalse(runtime.ShowsConnection, when);
            }

            NoCall("démarrage");
            flow.Start(cameraAlreadyGranted: false);
            NoCall("avertissement");
            flow.AcceptWarning(cameraAlreadyGranted: false);
            NoCall("explication de la caméra");
            flow.ConfirmCameraExplanation();
            NoCall("demande système");
            flow.OnCameraPermission(false);
            NoCall("caméra refusée");
            flow.OnResumedFromSettings(cameraGranted: false);
            NoCall("retour des réglages sans la caméra");

            flow.OnResumedFromSettings(cameraGranted: true);
            Assert.AreEqual(1, server.Calls, "connexion (profil) lancée au consentement, une fois");
            runtime.Update(0f);
            Assert.AreEqual(ConnectionState.Online, connection.State);
            Assert.AreEqual(0, offline.Calls);
        }

        [Test]
        public void Choosing_offline_play_releases_the_server_backend()
        {
            var server = new CountingBackend(FakeBackendMode.Offline);
            var offline = new CountingBackend(FakeBackendMode.Offline);
            var connection = new ConnectionScreen(new PresentationSettings());
            var (flow, runtime) = Runtime(server, offline, connection);
            flow.Start(cameraAlreadyGranted: true);
            flow.AcceptWarning(cameraAlreadyGranted: true);
            runtime.Update(0f);
            Assert.AreEqual(ConnectionState.OfflineOffer, connection.State);
            connection.ChooseOffline();
            Assert.IsNotNull(runtime.Update(0f), "session hors connexion");
            Assert.AreSame(offline, runtime.Backend);
            Assert.IsTrue(server.Disposed, "transport du serveur libéré");
            Assert.IsFalse(offline.Disposed);
        }
    }
}
