using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net.Json;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>
    /// <see cref="ProtobufMatchSocket"/> sur <c>ClientWebSocket</c> contre un VRAI Nakama et le match
    /// d'escouade du module (voir <see cref="RealServerTests"/> : ignoré sans <c>UNBOT_E2E_URL</c>).
    /// </summary>
    public sealed class RealtimeSocketTests
    {
        private readonly List<IDisposable> _owned = new List<IDisposable>();

        [TearDown]
        public void TearDown()
        {
            foreach (IDisposable owned in _owned)
            {
                owned.Dispose();
            }

            _owned.Clear();
        }

        [Test]
        public void TwoPlayersJoinExchangeMatchDataAndLeave()
        {
            (HttpRpcTransport host, string matchId, string joinToken) = CreateSquad();
            HttpRpcTransport guest = Player();
            string joined = JsonValue.Parse(Call(guest, "rpc_join_squad", "{\"join_token\":\"" + joinToken + "\"}")).Get("match_id").AsString();
            Assert.AreEqual(matchId, joined);

            var hostEvents = new BlockingCollection<(IReadOnlyList<string> Joins, IReadOnlyList<string> Leaves)>();
            ProtobufMatchSocket hostSocket = Socket(host);
            hostSocket.PresenceChanged += (j, l) => hostEvents.Add((j, l));
            Wait(hostSocket.ConnectAsync(CancellationToken.None));
            MatchSocketJoin hostJoin = Wait(hostSocket.JoinMatchAsync(matchId, CancellationToken.None));
            Assert.AreEqual(36, hostJoin.LocalUserId.Length, "identifiant de joueur : un UUID");
            Assert.IsEmpty(hostJoin.PresentUserIds);

            // Le non-hôte passe par MatchTransport : entrée, réception décodée par MatchCodec.
            var guestTransport = new MatchTransport(Socket(guest), new StopwatchClock());
            Wait(guestTransport.JoinAsync(matchId, CancellationToken.None));
            Assert.AreEqual(MatchConnectionState.Connected, guestTransport.State);
            CollectionAssert.Contains(guestTransport.MemberUserIds, hostJoin.LocalUserId);
            // Observé : l'hôte reçoit d'abord l'événement de sa propre entrée, puis celle de l'entrant.
            bool guestSeen = false;
            while (!guestSeen && hostEvents.TryTake(out var presence, 5000))
            {
                guestSeen = presence.Joins.Contains(guestTransport.LocalUserId);
            }

            Assert.IsTrue(guestSeen, "présence de l'entrant reçue par l'hôte");

            // L'hôte envoie sa pose ; le serveur la relaie au non-hôte dans une ServerFrame (ADR 0008).
            ServerFrameMessage frame = null;
            for (int i = 0; i < 50 && frame == null; i++)
            {
                hostSocket.Send(matchId, (long)MatchOpCode.PlayerState, MatchCodec.Encode(new PlayerStateMessage { Tick = (uint)(i + 1), Weapon = WeaponId.Pistol }));
                Thread.Sleep(100);
                while (frame == null && guestTransport.TryReceive(out ReceivedMatchMessage received))
                {
                    frame = received.Message is ServerFrameMessage f && f.Players.Count > 0 ? f : null;
                }
            }

            Assert.IsNotNull(frame, "ServerFrame avec la pose de l'hôte reçue en 5 s");
            Assert.AreNotEqual(0u, frame.Players[0].Seat, "siège attribué par le serveur");
            Assert.AreEqual(0, guestTransport.RejectedMessages, "tout ce que le serveur envoie se décode");

            Wait(hostSocket.LeaveMatchAsync(matchId, CancellationToken.None));
            Assert.IsTrue(hostSocket.IsConnected, "quitter le match ne ferme pas le socket");
            Wait(guestTransport.LeaveAsync(CancellationToken.None));
        }

        /// <summary>B1 : Nakama envoie SquadRoster et WaveState AVANT la réponse à match_join ; l'hôte doit
        /// être connu après l'entrée et après une reprise, sans que le transport l'écrase.</summary>
        [Test]
        public void HostIsKnownAfterEntryAndAfterAResume()
        {
            (HttpRpcTransport host, string matchId, string joinToken) = CreateSquad();
            HttpRpcTransport guest = Player();
            Call(guest, "rpc_join_squad", "{\"join_token\":\"" + joinToken + "\"}");

            var hostTransport = new MatchTransport(Socket(host), new StopwatchClock());
            Wait(hostTransport.JoinAsync(matchId, false, CancellationToken.None)); // sans se dire créateur
            Assert.IsTrue(Until(hostTransport, () => hostTransport.IsLocalHost), "hôte désigné par le SquadRoster d'entrée");

            ProtobufMatchSocket guestSocket = Socket(guest);
            var guestTransport = new MatchTransport(guestSocket, new StopwatchClock());
            var changes = new ConcurrentQueue<(string Host, bool Local)>();
            guestTransport.HostChanged += (h, l) => changes.Enqueue((h, l));
            Wait(guestTransport.JoinAsync(matchId, CancellationToken.None));
            Until(guestTransport, () => guestTransport.HostUserId.Length > 0);
            Assert.AreEqual(hostTransport.LocalUserId, guestTransport.HostUserId, "hôte connu dès l'entrée");
            Assert.AreEqual(2u, guestTransport.LocalSeat);
            Assert.IsTrue(Drain(guestTransport).Any(m => m is WaveStateMessage), "WaveState d'entrée gardé");

            Wait(guestSocket.CloseAsync(CancellationToken.None));
            Assert.IsTrue(Until(guestTransport, () => guestTransport.State == MatchConnectionState.Connected && guestTransport.HostUserId.Length > 0, 10), "reprise en moins de 10 s");
            Assert.AreEqual(hostTransport.LocalUserId, guestTransport.HostUserId, "hôte connu après la reprise");
            CollectionAssert.AreEqual(new[] { (hostTransport.LocalUserId, false), (string.Empty, false), (hostTransport.LocalUserId, false) }, changes);
            Assert.AreEqual(0, guestTransport.RejectedMessages);

            Wait(guestTransport.LeaveAsync(CancellationToken.None));
            Wait(hostTransport.LeaveAsync(CancellationToken.None));
        }

        /// <summary>ADR 0015 : le SquadRoster reçu porte, siège par siège, le pseudonyme que rend rpc_get_profile.</summary>
        [Test]
        public void RosterCarriesEachMembersDisplayName()
        {
            (HttpRpcTransport host, string matchId, string joinToken) = CreateSquad();
            HttpRpcTransport guest = Player();
            Call(guest, "rpc_join_squad", "{\"join_token\":\"" + joinToken + "\"}");
            string hostName = JsonValue.Parse(Call(host, "rpc_get_profile", "{}")).Get("display_name").AsString();
            string guestName = JsonValue.Parse(Call(guest, "rpc_get_profile", "{}")).Get("display_name").AsString();
            Assert.IsNotEmpty(hostName);
            Assert.IsNotEmpty(guestName);

            var guestTransport = new MatchTransport(Socket(guest), new StopwatchClock());
            var names = new ConcurrentQueue<(uint Seat, string Name)>();
            guestTransport.SeatDisplayNameChanged += (seat, name) => names.Enqueue((seat, name));
            Wait(guestTransport.JoinAsync(matchId, CancellationToken.None));
            Assert.IsTrue(Until(guestTransport, () => guestTransport.DisplayNameOfSeat(2).Length > 0, 5), "pseudonymes reçus");
            Assert.AreEqual((hostName, guestName), (guestTransport.DisplayNameOfSeat(1), guestTransport.DisplayNameOfSeat(2)));
            CollectionAssert.AreEqual(new[] { (1u, hostName), (2u, guestName) }, names.Take(2), "un événement par siège, à l'entrée");
            Assert.AreEqual(0, guestTransport.RejectedMessages);

            Wait(guestTransport.LeaveAsync(CancellationToken.None));
        }

        /// <summary>ADR 0012 : l'instant de capture part dans l'horloge du match et revient tel quel au nouveau joueur.</summary>
        [Test]
        public void ColocSampleKeepsItsMatchTimeThroughTheServer()
        {
            (HttpRpcTransport host, string matchId, string joinToken) = CreateSquad();
            HttpRpcTransport guest = Player();
            Call(guest, "rpc_join_squad", "{\"join_token\":\"" + joinToken + "\"}");
            var clock = new StopwatchClock();
            var hostTransport = new MatchTransport(Socket(host), clock);
            var guestTransport = new MatchTransport(Socket(guest), clock);
            Wait(hostTransport.JoinAsync(matchId, true, CancellationToken.None));
            Wait(guestTransport.JoinAsync(matchId, CancellationToken.None));
            var send = new ColocChannel(hostTransport, clock, hostTransport.MatchClock);
            var receive = new ColocChannel(guestTransport, clock, guestTransport.MatchClock);

            double sentMatchTime = double.NaN;
            bool received = false;
            for (int i = 0; i < 100 && !received; i++)
            {
                hostTransport.Send(new PlayerStateMessage { Tick = (uint)(i + 1) }); // le serveur envoie des trames
                hostTransport.Update();
                guestTransport.Update();
                double capture = clock.ElapsedSeconds - 0.03; // image AR capturée 30 ms avant l'envoi
                if (double.IsNaN(sentMatchTime) && send.SendHostSample(System.Numerics.Vector3.One, System.Numerics.Quaternion.Identity, true, 0.12f, capture))
                {
                    sentMatchTime = hostTransport.MatchClock.ToMatchSeconds(capture);
                }

                while (guestTransport.TryReceive(out ReceivedMatchMessage m))
                {
                    receive.Receive(m.Message);
                }

                received = receive.TryTakeHostSample(out ColocSampleMessage sample, out double local) && Check(sample, local);
                Thread.Sleep(50);
            }

            Assert.IsTrue(received, "ColocSample reçu en 5 s");

            bool Check(ColocSampleMessage sample, double local)
            {
                Assert.AreEqual(sentMatchTime, sample.MatchTimeS, "match_time_s recopié tel quel");
                Assert.Greater(sample.ServerTimeMs, 0UL, "server_time_ms rempli par le serveur");
                Assert.AreEqual(clock.ElapsedSeconds, local, 1.0, "converti en heure locale par l'horloge du match du nouveau joueur");
                return true;
            }
        }

        [Test]
        public void JoinWithoutSeatIsRefusedAndUnknownMatchIsNotFound()
        {
            (_, string matchId, _) = CreateSquad();
            ProtobufMatchSocket stranger = Socket(Player());
            Wait(stranger.ConnectAsync(CancellationToken.None));

            var refused = Assert.Throws<RealtimeErrorException>(() => Wait(stranger.JoinMatchAsync(matchId, CancellationToken.None)));
            Assert.AreEqual(5, refused.Code, "MATCH_JOIN_REJECTED : pas passé par rpc_join_squad");
            var unknown = Assert.Throws<RealtimeErrorException>(() => Wait(stranger.JoinMatchAsync(Guid.NewGuid() + ".unbot1", CancellationToken.None)));
            Assert.AreEqual(4, unknown.Code, "MATCH_NOT_FOUND");
            Assert.IsTrue(stranger.IsConnected, "un refus ne ferme pas le socket");
        }

        [Test]
        public void InvalidTokenIsRefusedAndServerErrorsAreCounted()
        {
            HttpRpcTransport player = Player();
            var bad = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(new Uri(player.BaseUrl), _ => Task.FromResult("invalide")));
            _owned.Add(bad);
            Assert.IsInstanceOf<WebSocketException>(Assert.Throws<AggregateException>(() => bad.ConnectAsync(CancellationToken.None).Wait(10000)).InnerException);

            int closed = 0;
            ProtobufMatchSocket socket = Socket(player);
            socket.Closed += () => Interlocked.Increment(ref closed);
            Wait(socket.ConnectAsync(CancellationToken.None));
            socket.Send("pas-un-match", 1, new byte[] { 8, 1 }); // Nakama répond Error sans cid
            Assert.That(() => socket.ServerErrors, Is.EqualTo(1).After(10000, 50));
            Assert.AreEqual(3, socket.LastServerErrorCode, "BAD_INPUT");
            Assert.IsTrue(socket.IsConnected, "observé : Nakama 3.42.0 ne ferme pas la session");

            Wait(socket.CloseAsync(CancellationToken.None));
            Assert.AreEqual(1, Volatile.Read(ref closed));
            Assert.IsFalse(socket.IsConnected);
            Wait(socket.ConnectAsync(CancellationToken.None));
            Assert.IsTrue(socket.IsConnected, "une connexion neuve après la fermeture");
        }

        /// <summary>Appelle Update jusqu'à ce que la condition tienne (vrai) ou que le délai passe (faux).
        /// L'ordre « SquadRoster avant la réponse à match_join » n'est pas une garantie de Nakama.</summary>
        private static bool Until(MatchTransport transport, Func<bool> condition, double seconds = 2)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            transport.Update();
            while (!condition() && watch.Elapsed.TotalSeconds < seconds)
            {
                Thread.Sleep(10);
                transport.Update();
            }

            return condition();
        }

        private static List<IMatchMessage> Drain(MatchTransport transport)
        {
            var messages = new List<IMatchMessage>();
            while (transport.TryReceive(out ReceivedMatchMessage m))
            {
                messages.Add(m.Message);
            }

            return messages;
        }

        private static T Wait<T>(Task<T> task)
        {
            Wait((Task)task);
            return task.Result;
        }

        private static void Wait(Task task)
        {
            try
            {
                Assert.IsTrue(task.Wait(TimeSpan.FromSeconds(15)), "pas de réponse en 15 s");
            }
            catch (AggregateException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }

        private static string Call(HttpRpcTransport player, string rpc, string json)
        {
            RpcReply reply = player.CallAsync(rpc, json, CancellationToken.None).Result;
            Assert.AreEqual(RpcStatus.Ok, reply.Status, rpc + " : " + reply.Detail);
            return reply.Body;
        }

        private HttpRpcTransport Player()
        {
            HttpRpcTransport player = RealServerTests.Connect();
            _owned.Add(player);
            Assert.AreEqual(RpcStatus.Ok, player.AuthenticateAsync(CancellationToken.None).Result.Status);
            return player;
        }

        private (HttpRpcTransport Host, string MatchId, string JoinToken) CreateSquad()
        {
            HttpRpcTransport host = Player();
            JsonValue squad = JsonValue.Parse(Call(host, "rpc_create_squad", "{\"cell\":\"" + RealServerTests.Cell + "\"}"));
            return (host, squad.Get("match_id").AsString(), squad.Get("join_token").AsString());
        }

        private ProtobufMatchSocket Socket(HttpRpcTransport player)
        {
            var socket = new ProtobufMatchSocket(ProtobufMatchSocket.Connector(new Uri(player.BaseUrl), _ => Task.FromResult(player.Token)));
            _owned.Add(socket);
            return socket;
        }

        private sealed class StopwatchClock : IClock
        {
            private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();

            public double ElapsedSeconds => _watch.Elapsed.TotalSeconds;
        }
    }
}
