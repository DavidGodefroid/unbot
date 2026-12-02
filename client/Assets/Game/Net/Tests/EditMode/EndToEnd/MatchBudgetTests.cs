using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net.Json;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>
    /// Budget réseau MESURÉ contre un VRAI Nakama et le module de l'ADR 0010 (ignoré sans
    /// <c>UNBOT_E2E_URL</c>, voir <see cref="RealServerTests"/>), par la pile complète du client :
    /// <see cref="MatchTransport"/>, <see cref="ProtobufMatchSocket"/>, <c>ClientWebSocket</c>. Octets
    /// de charge utile WebSocket comptés sous le socket (<see cref="CountingWebSocket"/>).
    /// <para>Ce qui est joué : 4 joueurs qui bougent (1,2 m/s, 70 °/s), le groupe que le serveur compose
    /// pour quatre comptes neufs (12 robots observés), placé par l'hôte, ses 6 premiers robots en
    /// mouvement (1,2 à 2,4 m/s) comme dans le test du serveur, envois décalés de 23 ms d'un client à
    /// l'autre, 20 s après 3 s de mise en route. Ce qui
    /// ne l'est PAS : les événements (tirs de joueurs et de robots, dégâts, kills). Ce test mesure donc
    /// la charge de base de la pile du client, pas le critère de l'ADR 0010 point 10 avec ses deux
    /// profils d'événements : celui-ci est mesuré par le test du serveur (<c>squad_bandwidth_test.go</c>,
    /// clients Go).</para>
    /// </summary>
    public sealed class MatchBudgetTests
    {
        private const double BudgetBitsPerSecond = 20000;
        private const double WarmUpSeconds = 3;
        private const double MeasureSeconds = 20;
        private const double RingM = 35;
        private const double PhaseOffsetSeconds = 0.023;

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
        public void BaseLoadWithoutEventsIsMeasuredUnderTwentyKilobitsPerSecond()
        {
            var squad = new List<(MatchTransport Transport, CountingWebSocket.Counter Bytes)>();
            HttpRpcTransport host = Player();
            JsonValue created = JsonValue.Parse(Call(host, "rpc_create_squad", "{\"cell\":\"" + RealServerTests.Cell + "\"}"));
            string matchId = created.Get("match_id").AsString();
            string token = created.Get("join_token").AsString();
            for (int i = 0; i < 4; i++)
            {
                HttpRpcTransport player = i == 0 ? host : Player();
                if (i > 0)
                {
                    Call(player, "rpc_join_squad", "{\"join_token\":\"" + token + "\"}");
                    token = JsonValue.Parse(Call(host, "rpc_create_squad", "{}")).Get("join_token").AsString(); // usage unique (ADR 0011)
                }

                var bytes = new CountingWebSocket.Counter();
                Func<CancellationToken, Task<WebSocket>> connect = ProtobufMatchSocket.Connector(new Uri(player.BaseUrl), _ => Task.FromResult(player.Token));
                var socket = new ProtobufMatchSocket(async c => new CountingWebSocket(await connect(c).ConfigureAwait(false), bytes));
                _owned.Add(socket);
                var transport = new MatchTransport(socket, new StopwatchClock());
                Assert.IsTrue(transport.JoinAsync(matchId, i == 0, CancellationToken.None).Wait(15000));
                squad.Add((transport, bytes));
            }

            MatchTransport hostTransport = squad[0].Transport;
            AwaitWave(squad, MatchPhase.Scanning); // comme le test du serveur : le rapport de surface n'est lu qu'au scan
            hostTransport.Send(new PlacementReportMessage { PlayableAreaM2 = 200 });
            WaveStateMessage wave = AwaitWave(squad, MatchPhase.Encounter);
            int robots = wave.Spawns.Count;
            Assert.Greater(robots, 0, "groupe composé par le serveur");
            hostTransport.Send(new PlacementReportMessage
            {
                Robots = wave.Spawns.Select((s, i) => new RobotPlacementData { RobotId = s.RobotId, Position = RobotPose(i, s.RobotId, 0).Position }).ToArray(),
            });

            var clock = System.Diagnostics.Stopwatch.StartNew();
            (long In, long Out)[] start = null;
            var frames = 0;
            for (int step = 0; clock.Elapsed.TotalSeconds < WarmUpSeconds + MeasureSeconds; step++)
            {
                double t = clock.Elapsed.TotalSeconds;
                if (start == null && t >= WarmUpSeconds)
                {
                    start = squad.Select(p => p.Bytes.Snapshot()).ToArray();
                    frames = 0;
                }

                // Envois décalés de 23 ms d'un client à l'autre, comme le test du serveur : des téléphones
                // ne démarrent pas au même instant, et la cadence de 10 Hz garde ce décalage.
                for (int i = 0; i < squad.Count; i++)
                {
                    if (t >= i * PhaseOffsetSeconds)
                    {
                        squad[i].Transport.Send(PlayerPose(i, t, step));
                        if (i == 0)
                        {
                            hostTransport.Send(new RobotSnapshotMessage { Tick = (uint)step, Robots = wave.Spawns.Select((s, r) => RobotPose(r, s.RobotId, t)).ToArray() });
                        }

                        squad[i].Transport.Update();
                    }
                }

                while (squad[1].Transport.TryReceive(out ReceivedMatchMessage m))
                {
                    frames += m.Message is ServerFrameMessage ? 1 : 0;
                }

                foreach ((MatchTransport transport, _) in squad.Where((_, i) => i != 1))
                {
                    while (transport.TryReceive(out _))
                    {
                    }
                }

                Thread.Sleep(Math.Max(0, (int)(((step + 1) / 30.0 - clock.Elapsed.TotalSeconds) * 1000)));
            }

            double Kbps(long bytes) => bytes * 8 / MeasureSeconds / 1000;
            (long In, long Out)[] end = squad.Select(p => p.Bytes.Snapshot()).ToArray();
            double hostSent = Kbps(end[0].Out - start[0].Out), guestSent = Kbps(end[1].Out - start[1].Out), guestReceived = Kbps(end[1].In - start[1].In);
            TestContext.Progress.WriteLine($"MESURÉ contre Nakama, {robots} robots dont {Math.Min(6, robots)} mobiles, sans événements, {MeasureSeconds} s : " +
                $"reçu non-hôte {guestReceived:F1} kbit/s ({frames / MeasureSeconds:F1} trames/s), envoyé hôte {hostSent:F1}, envoyé non-hôte {guestSent:F1}");
            Assert.AreEqual(0, squad.Sum(p => p.Transport.RejectedMessages + p.Transport.UnresolvedDeltas), "tout se décode, chaque variation a sa base");
            Assert.Less(guestReceived, BudgetBitsPerSecond / 1000);
            Assert.Less(hostSent, BudgetBitsPerSecond / 1000);
            Assert.Less(guestSent, BudgetBitsPerSecond / 1000);
        }

        private static WaveStateMessage AwaitWave(List<(MatchTransport Transport, CountingWebSocket.Counter Bytes)> squad, MatchPhase phase)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(15))
            {
                foreach ((MatchTransport transport, _) in squad)
                {
                    transport.Update();
                }

                while (squad[0].Transport.TryReceive(out ReceivedMatchMessage m))
                {
                    if (m.Message is WaveStateMessage wave && wave.Phase == phase && (phase != MatchPhase.Encounter || wave.Spawns.Count > 0))
                    {
                        return wave;
                    }
                }

                Thread.Sleep(20);
            }

            Assert.Fail("pas de WaveState en " + phase + " en 15 s");
            return null;
        }

        /// <summary>Joueur i : marche autour de sa place à 1,2 m/s, tourne la tête à 70 °/s (comme le test du serveur).</summary>
        private static PlayerStateMessage PlayerPose(int i, double t, int step)
        {
            double phase = 1.5 * t + i;
            var home = new Vector3(i == 1 ? 3 : i == 3 ? -3 : 0, 1.5f, i == 2 ? -3 : 0);
            float yaw = (float)((70 * t + 90 * i) * Math.PI / 180);
            return new PlayerStateMessage
            {
                Tick = (uint)step, Weapon = WeaponId.Pistol, InCover = ((int)(t / 2.5) + i) % 2 == 0,
                Position = home + new Vector3((float)(0.8 * Math.Cos(phase)), 0, (float)(0.8 * Math.Sin(phase))),
                Rotation = Quaternion.CreateFromYawPitchRoll(yaw, (float)(0.087 * Math.Sin(t)), 0),
            };
        }

        /// <summary>Robot i sur un cercle de 35 m : les 6 premiers avancent (1,2 à 2,4 m/s), 2 visent, les autres à couvert.</summary>
        private static RobotPoseData RobotPose(int i, uint id, double t)
        {
            double angle = i * 2 * Math.PI / 12 + (i < 6 ? (1.2 + 0.24 * i) * t / RingM : 0);
            return new RobotPoseData
            {
                RobotId = id, TargetSeat = (uint)(i % 4 + 1),
                State = i < 6 ? RobotState.Advancing : i < 8 ? RobotState.Aiming : RobotState.InCover,
                AimProgress = i is >= 6 and < 8 ? (float)(t % 2 / 2) : 0,
                Position = new Vector3((float)(RingM * Math.Cos(angle)), 0, (float)(RingM * Math.Sin(angle))),
                Yaw = (float)(angle + Math.PI / 2),
            };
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

        private sealed class StopwatchClock : IClock
        {
            private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();

            public double ElapsedSeconds => _watch.Elapsed.TotalSeconds;
        }
    }
}
