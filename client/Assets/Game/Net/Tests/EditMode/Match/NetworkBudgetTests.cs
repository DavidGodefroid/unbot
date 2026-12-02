using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Budget réseau (section 5 : moins de 20 kbit/s par client), mesuré sur le critère du point 9
    /// de l'ADR 0008 : 60 s de combat à 4 joueurs et 12 robots dont la moitié se déplacent, octets
    /// de charge utile WebSocket envoyés et reçus par chaque client. Ici sans serveur : les envois
    /// passent par le vrai <see cref="MatchTransport"/>, les réceptions sont les trames que le
    /// serveur doit produire selon l'ADR, encodées par <see cref="MatchCodec"/>. Le test
    /// d'intégration contre Nakama du point 9 reste à écrire côté serveur (issue #20).
    /// </summary>
    public sealed class NetworkBudgetTests
    {
        /// <summary>20 kbit/s, en octets par seconde.</summary>
        private const double BudgetBytesPerSecond = 20000 / 8.0;

        private const double Seconds = 60;

        /// <summary>Identifiant de match Nakama : UUID, point, nom du nœud (« nakama1 » en développement).</summary>
        private const string MatchId = "0e8a7c2b-4f1d-4c4e-9d8a-6b2f1e3c5a7d.nakama1";

        // Combat typique (hypothèses de ce test, pas des réglages) : chaque joueur tire au fusil
        // d'assaut (9 coups/s, balance/weapons.json) la moitié du temps et touche une fois sur
        // deux ; chaque robot tire une fois toutes les 3 s.
        private const double ShotsPerSecond = 9 * 0.5;
        private const double HitShare = 0.5;
        private const double RobotShotsPerSecond = 12 / 3.0;

        /// <summary>
        /// Enveloppe JSON du SDK Nakama 3.23.0 pour un envoi, observée avec le SDK réel (prototype
        /// jetable, voir client/README.md) : <c>{"match_data_send":{"match_id":"…","op_code":"1","presences":[],"data":"…base64…"}}</c>.
        /// </summary>
        internal static int SentEnvelope(long opCode, int payload) =>
            "{\"match_data_send\":{\"match_id\":\"\",\"op_code\":\"\",\"presences\":[],\"data\":\"\"}}".Length + MatchId.Length + Digits(opCode) + Base64(payload);

        /// <summary>
        /// ESTIMATION : enveloppe d'une réception écrite par le serveur (protojson de Nakama),
        /// <c>{"match_data":{"match_id":"…","op_code":"17","data":"…","reliable":true}}</c>. Le SDK
        /// lit bien cette forme (prototype) ; la forme exacte écrite par Nakama 3.42.0 n'a pas été observée.
        /// </summary>
        internal static int ReceivedEnvelope(long opCode, int payload) =>
            "{\"match_data\":{\"match_id\":\"\",\"op_code\":\"\",\"data\":\"\",\"reliable\":true}}".Length + MatchId.Length + Digits(opCode) + Base64(payload);

        /// <summary>Critère de l'ADR 0008, point 9 : charge utile WebSocket, enveloppe comprise.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void SentStaysUnderTwentyKilobitsPerSecond(bool host)
        {
            Usage usage = Simulate(host);
            double sent = usage.Sent / Seconds;
            TestContext.WriteLine($"{(host ? "hôte" : "client")} : {sent * 8 / 1000:F1} kbit/s envoyés, dont Protobuf {usage.SentProtobuf * 8 / 1000 / Seconds:F1}");
            Assert.Less(sent, BudgetBytesPerSecond);
        }

        [Test]
        public void ReceivedStaysUnderTwentyKilobitsPerSecond()
        {
            Usage usage = Simulate(false);
            double received = usage.Received / Seconds;
            TestContext.WriteLine($"client : {received * 8 / 1000:F1} kbit/s reçus, dont Protobuf {usage.ReceivedProtobuf * 8 / 1000 / Seconds:F1}");
            Assert.Less(received, BudgetBytesPerSecond);
        }

        private static Usage Simulate(bool host)
        {
            var clock = new ManualClock();
            var socket = new FakeMatchSocket("moi", "b", "c", "d");
            var transport = new MatchTransport(socket, clock);
            transport.JoinAsync(MatchId, host, CancellationToken.None).GetAwaiter().GetResult();
            var random = new Random(9);
            double shotDebt = 0, robotShotDebt = 0;
            var usage = new Usage();
            const double step = 1.0 / 30;
            for (int tick = 0; tick < Seconds * 30; tick++)
            {
                double t = tick * step;
                transport.Send(new PlayerStateMessage
                {
                    Tick = (uint)tick, Position = Walk(0, t), Rotation = Quaternion.Normalize(new Quaternion(0.01f * (float)Math.Sin(t), (float)Math.Sin(t / 3), 0.02f, 1)),
                    Weapon = WeaponId.AssaultRifle,
                });
                if (host)
                {
                    transport.Send(new RobotSnapshotMessage { Tick = (uint)tick, Robots = Robots(t).ToArray() });
                }

                for (shotDebt += ShotsPerSecond * step; shotDebt >= 1; shotDebt--)
                {
                    transport.Send(new ShotClaimMessage { Weapon = WeaponId.AssaultRifle, Origin = Walk(0, t), Direction = Vector3.UnitZ, RobotId = 3, Distance = 6.5f });
                }

                for (robotShotDebt += RobotShotsPerSecond * step; robotShotDebt >= 1; robotShotDebt--)
                {
                    string target = "moi b c d".Split(' ')[random.Next(4)];
                    var intent = new RobotFireIntentMessage { RobotId = (uint)random.Next(1, 13), TargetUserId = target, Muzzle = new Vector3(2.5f, 1.2f, 4.75f), ShotSeq = (uint)tick };
                    if (host)
                    {
                        transport.Send(intent);
                    }
                    else
                    {
                        usage.Receive(intent);
                    }

                    if (target == "moi")
                    {
                        transport.Send(new DamageReportMessage { RobotId = intent.RobotId, ShotSeq = intent.ShotSeq, Blocked = random.NextDouble() < 0.5 });
                        usage.Receive(new ScoreUpdateMessage { UserId = "moi", StreakScore = 1200, Multiplier = 1.4f, Health = 60 });
                    }
                }

                if (tick % 3 == 0)
                {
                    usage.Receive(Frame(tick, t));
                }

                // Touches des quatre joueurs : RobotDamaged à tous, et de temps en temps un kill avec son score.
                for (int hit = 0; hit < 4 && random.NextDouble() < ShotsPerSecond * HitShare * step; hit++)
                {
                    usage.Receive(new RobotDamagedMessage { RobotId = 3, Health = 40, ByUserId = "b" });
                    if (random.NextDouble() < 0.1)
                    {
                        usage.Receive(new KillConfirmedMessage { RobotId = 3, ByUserId = "b", Points = 15, AssistUserIds = new[] { "c" } });
                        usage.Receive(new ScoreUpdateMessage { UserId = "b", StreakScore = 400, Multiplier = 1.2f, Health = 100 });
                    }
                }

                transport.Update();
                clock.Advance(step);
            }

            usage.Sent = socket.Sent.Sum(s => SentEnvelope(s.OpCode, s.Payload.Length));
            usage.SentProtobuf = socket.Sent.Sum(s => s.Payload.Length);
            foreach (var g in socket.Sent.GroupBy(s => s.OpCode))
            {
                TestContext.WriteLine($"  envoi {g.Key} : {g.Count()} messages, {g.Sum(s => SentEnvelope(s.OpCode, s.Payload.Length)) / Seconds:F0} o/s, charge moyenne {g.Average(s => s.Payload.Length):F0} o");
            }
            return usage;
        }

        /// <summary>La trame que le serveur envoie à « moi » : l'état des trois autres et les robots changés.</summary>
        private static ServerFrameMessage Frame(int tick, double t)
        {
            bool full = tick % 30 == 0;
            var robots = Robots(t).Where(r => full || r.RobotId % 2 == 0).Select(r => new CompactRobotPose
            {
                RobotId = r.RobotId, Position = r.Position, Yaw = r.Yaw, State = r.State, TargetSeat = (uint)(r.RobotId % 4) + 1, AimProgress = r.AimProgress,
            }).ToArray();
            return new ServerFrameMessage
            {
                Tick = (uint)tick,
                Players = Enumerable.Range(1, 3).Select(seat => new SeatedPlayerState
                {
                    Seat = (uint)seat + 1,
                    State = new PlayerStateMessage
                    {
                        Tick = (uint)(tick + (1000 * seat)), Position = Walk(seat, t),
                        Rotation = Quaternion.Normalize(new Quaternion(0.01f, (float)Math.Sin(t + seat), 0.02f, 1)), Weapon = WeaponId.AssaultRifle,
                    },
                }).ToArray(),
                Robots = new CompactRobotSnapshotMessage { Tick = (uint)tick, Robots = robots, Full = full },
            };
        }

        /// <summary>Douze robots : les pairs marchent et visent, les impairs sont à couvert.</summary>
        private static IEnumerable<RobotPoseData> Robots(double t)
        {
            for (uint id = 1; id <= 12; id++)
            {
                bool moving = id % 2 == 0;
                yield return new RobotPoseData
                {
                    RobotId = id,
                    Position = moving ? Walk((int)id, t) : new Vector3(id, 0, -id),
                    Yaw = moving ? (float)(t + id) % 3 : 0.5f,
                    State = moving ? RobotState.Advancing : RobotState.InCover,
                    AimProgress = moving ? (float)(t % 1) : 0,
                };
            }
        }

        private static Vector3 Walk(int who, double t) =>
            new Vector3((float)(3 * Math.Sin((0.4 * t) + who)), 1.4f + (0.05f * (float)Math.Sin(2 * t)), (float)(3 * Math.Cos((0.3 * t) + who)));

        private sealed class Usage
        {
            public double Sent { get; set; }

            public double SentProtobuf { get; set; }

            public double Received { get; private set; }

            public double ReceivedProtobuf { get; private set; }

            public void Receive(IMatchMessage message)
            {
                int length = MatchCodec.Encode(message).Length;
                ReceivedProtobuf += length;
                Received += ReceivedEnvelope((long)message.OpCode, length);
            }
        }

        private static int Digits(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;

        private static int Base64(int bytes) => (bytes + 2) / 3 * 4;
    }
}
