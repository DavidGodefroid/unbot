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
    /// ESTIMATION SANS SERVEUR du budget réseau (section 5 : moins de 20 kbit/s par client) selon le
    /// critère de l'ADR 0010, point 10. Les trames reçues sont FABRIQUÉES par ce test : il ne prouve
    /// pas que le budget est tenu, seulement que la pile du client, nourrie de trames de la forme
    /// attendue, n'ajoute rien au-delà. La mesure contre le vrai serveur est dans
    /// <c>EndToEnd/MatchBudgetTests</c> (charge de base, sans événements) et dans le test du serveur
    /// (<c>squad_bandwidth_test.go</c>, deux profils). Hypothèses : 60 s de combat, 4 joueurs, 12 robots dont 6 bougent (annexe A : 2,4 m/s au plus,
    /// pas de visée en mouvement, 2 robots immobiles en visée), octets de charge utile WebSocket
    /// envoyés et reçus, deux profils d'événements. Sans serveur : les envois passent par le vrai
    /// <see cref="MatchTransport"/> et la vraie enveloppe <see cref="RealtimeEnvelope.MatchDataSend"/> ;
    /// les réceptions sont les <c>ServerFrame</c> qu'un serveur à jour de l'ADR 0010 produit pour un
    /// non-hôte (à chaque pas de 15 Hz qui a du nouveau, coéquipiers et robots en variations, tous
    /// les robots toutes les 5 s, événements groupés), dans une enveloppe <c>MatchData</c> réelle
    /// (sans présence, <c>reliable</c> vrai). Identifiant de match de 36 + 1 + 2 caractères (nœud
    /// <c>u1</c>), identifiants de joueur de 36 caractères. Les surcoûts WebSocket, TCP, TLS et radio
    /// ne sont pas comptés.
    /// </summary>
    public sealed class NetworkBudgetEstimateTests
    {
        private const double BudgetBytesPerSecond = 20000 / 8.0;
        private const double Seconds = 60;
        private const double SimStep = 1.0 / 30;
        private const double ServerStep = 1.0 / 15;
        private const string MatchId = "0e8a7c2b-4f1d-4c4e-9d8a-6b2f1e3c5a7d.u1";

        /// <summary>Sièges 1 (hôte) à 4 ; le non-hôte mesuré a le siège 2.</summary>
        private static readonly string[] Users =
        {
            "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222",
            "33333333-3333-4333-8333-333333333333", "44444444-4444-4444-8444-444444444444",
        };

        public enum Profile
        {
            /// <summary>Test d'intégration du serveur : 1 tir de joueur/s et 1 tir de robot/s pour l'escouade, tirs de robot bloqués.</summary>
            Light,

            /// <summary>4,5 ShotClaim/s par joueur, une touche sur deux, un kill pour dix touches, 4 tirs de robot/s dont la moitié non bloqués.</summary>
            Sustained,
        }

        [Test]
        public void SentEnvelopeIsTheMeasuredOne()
        {
            Assert.AreEqual(39, MatchId.Length);
            Assert.AreEqual(49 - 4, RealtimeEnvelope.MatchDataSend(MatchId, 20, Array.Empty<byte>(), false).Length, "ADR 0010 : + 49 avec 43 caractères");
            Assert.AreEqual(49 - 4 + 2, ReceivedEnvelope(17, 0), "ADR 0010 : + 49 à vide avec 43 caractères et reliable faux, + 2 avec reliable vrai");
            Assert.AreEqual(55 - 4, ReceivedEnvelope(17, 128) - 128, "ADR 0010 : + 55 dès 128 octets avec 43 caractères");
        }

        [TestCase(Profile.Light, true)]
        [TestCase(Profile.Light, false)]
        [TestCase(Profile.Sustained, true)]
        [TestCase(Profile.Sustained, false)]
        public void ServerlessEstimateOfSentIsUnderTwentyKilobitsPerSecond(Profile profile, bool host)
        {
            double sent = new Combat(profile).Run(host).Sent / Seconds;
            TestContext.WriteLine($"{profile}, {(host ? "hôte" : "non-hôte")} : {sent * 8 / 1000:F1} kbit/s envoyés (estimation sans serveur)");
            Assert.Less(sent, BudgetBytesPerSecond);
        }

        [TestCase(Profile.Light)]
        [TestCase(Profile.Sustained)]
        public void ServerlessEstimateOfReceivedIsUnderTwentyKilobitsPerSecondAndRebuildsExactly(Profile profile)
        {
            var combat = new Combat(profile);
            Usage usage = combat.Run(false);
            double received = usage.Received / Seconds;
            TestContext.WriteLine($"{profile}, non-hôte : {received * 8 / 1000:F1} kbit/s reçus (estimation sans serveur, trames fabriquées) en {usage.Frames} trames ; " +
                $"images extrapolées à 150 ms : robots {usage.ExtrapolatedRobots:P1}, coéquipiers {usage.ExtrapolatedTeammates:P1}");
            Assert.Less(received, BudgetBytesPerSecond);
            Assert.AreEqual(0, usage.Unresolved, "chaque variation a sa base");
            Assert.AreEqual(0, usage.Rejected);
            CollectionAssert.AreEqual(combat.LastSentRobots, usage.RebuiltRobots, "robots reconstruits à l'identique des derniers envois");
            CollectionAssert.AreEqual(combat.LastSentSeats, usage.RebuiltSeats, "coéquipiers reconstruits à l'identique");
        }

        /// <summary>Enveloppe <c>MatchData</c> reçue, écrite comme Nakama (protobuf Go) : sans présence, <c>reliable</c> vrai.</summary>
        private static int ReceivedEnvelope(long opCode, int payload)
        {
            var data = new ProtoWriter();
            data.String(1, MatchId);
            data.Int(3, opCode);
            data.Bytes(4, new byte[payload]);
            data.Bool(5, true);
            return 1 + Varint(data.Length) + data.Length; // champ 14 de rtapi.Envelope : étiquette, longueur, MatchData
        }

        private static int Varint(int value) => value < 128 ? 1 : value < 16384 ? 2 : 3;

        private sealed class Usage
        {
            public double Sent { get; set; }

            public double Received { get; set; }

            public int Frames { get; set; }

            public int Unresolved { get; set; }

            public int Rejected { get; set; }

            public double ExtrapolatedRobots { get; set; }

            public double ExtrapolatedTeammates { get; set; }

            public List<string> RebuiltRobots { get; } = new List<string>();

            public List<string> RebuiltSeats { get; } = new List<string>();
        }

        /// <summary>Un combat de 60 s, déterministe ; <see cref="Run"/> rend ce que mesure un client.</summary>
        private sealed class Combat
        {
            private readonly Profile _profile;
            private readonly Random _random = new Random(9);
            private readonly Dictionary<uint, CompactRobotPoseData> _sentRobots = new Dictionary<uint, CompactRobotPoseData>();
            private readonly Dictionary<uint, PlayerStateMessage> _sentSeats = new Dictionary<uint, PlayerStateMessage>();

            public Combat(Profile profile)
            {
                _profile = profile;
            }

            public List<string> LastSentRobots => _sentRobots.Values.OrderBy(r => r.RobotId).Select(Describe).ToList();

            public List<string> LastSentSeats => _sentSeats.Values.OrderBy(p => p.Seat).Select(Describe).ToList();

            private double PlayerShotsPerSecond => _profile == Profile.Light ? 0.25 : 4.5;

            private double RobotShotsPerSecond => _profile == Profile.Light ? 1 : 4;

            public Usage Run(bool host)
            {
                var clock = new ManualClock();
                var socket = new FakeMatchSocket(Users[host ? 0 : 1], Users.Where((_, i) => i != (host ? 0 : 1)).ToArray());
                var transport = new MatchTransport(socket, clock);
                transport.JoinAsync(MatchId, host, CancellationToken.None).GetAwaiter().GetResult();
                socket.Receive(new SquadRosterMessage { Seats = Users.Select((u, i) => new SeatAssignmentData { Seat = (uint)i + 1, UserId = u, Connected = true }).ToArray(), HostSeat = 1 });
                uint mySeat = host ? 1u : 2u;
                var usage = new Usage();
                var events = new ServerFrameMessage();
                var entities = new RemoteEntities();
                var views = new List<RobotView>();
                int robotFrames = 0, robotExtrapolated = 0, mateFrames = 0, mateExtrapolated = 0;
                double shotDebt = 0, robotShotDebt = 0, nextServerStep = 0, nextRender = 2;
                for (int tick = 0; tick < Seconds * 30; tick++)
                {
                    double t = tick * SimStep;
                    if (host)
                    {
                        transport.Send(new RobotSnapshotMessage { Tick = (uint)tick, Robots = Robots(t).ToArray() });
                    }

                    transport.Send(new PlayerStateMessage { Tick = (uint)tick, Position = Walk(mySeat, t), Rotation = Look(mySeat, t), Weapon = WeaponId.AssaultRifle });
                    for (shotDebt += 4 * PlayerShotsPerSecond * SimStep; shotDebt >= 1; shotDebt--)
                    {
                        uint shooter = (uint)_random.Next(1, 5);
                        if (shooter == mySeat)
                        {
                            transport.Send(new ShotClaimMessage { Weapon = WeaponId.AssaultRifle, Origin = Walk(mySeat, t), Direction = Vector3.Normalize(new Vector3(0.3f, -0.1f, 1)), RobotId = 4, Distance = 6.5f });
                        }

                        if (_profile == Profile.Light || _random.NextDouble() < 0.5)
                        {
                            events.RobotsDamaged = events.RobotsDamaged.Append(new RobotDamagedMessage { RobotId = (uint)_random.Next(1, 13), Health = _random.Next(1, 100), BySeat = shooter }).ToArray();
                            if (_profile == Profile.Sustained && _random.NextDouble() < 0.1)
                            {
                                events.Kills = events.Kills.Append(new KillConfirmedMessage { RobotId = 4, BySeat = shooter, Points = 150, AssistSeats = new uint[] { shooter % 4 + 1 } }).ToArray();
                                events.Scores = events.Scores.Append(new ScoreUpdateMessage { StreakScore = 1250, Multiplier = 1.4f, Health = 80, Seat = shooter }).ToArray();
                            }
                        }
                    }

                    for (robotShotDebt += RobotShotsPerSecond * SimStep; robotShotDebt >= 1; robotShotDebt--)
                    {
                        uint target = (uint)_random.Next(1, 5);
                        var intent = new RobotFireIntentMessage { RobotId = (uint)_random.Next(1, 13), Muzzle = new Vector3(2.5f, 1.2f, 4.75f), ShotSeq = (uint)tick, TargetSeat = target };
                        if (host)
                        {
                            transport.Send(intent);
                        }

                        events.FireIntents = events.FireIntents.Append(intent).ToArray();
                        bool blocked = _profile == Profile.Light || _random.NextDouble() < 0.5;
                        if (target == mySeat)
                        {
                            transport.Send(new DamageReportMessage { RobotId = intent.RobotId, ShotSeq = intent.ShotSeq, Blocked = blocked });
                        }

                        if (!blocked)
                        {
                            events.Scores = events.Scores.Append(new ScoreUpdateMessage { StreakScore = 900, Multiplier = 1.2f, Health = _random.Next(10, 100), Seat = target }).ToArray();
                        }
                    }

                    transport.Update();
                    for (; nextServerStep <= t + 1e-9; nextServerStep += ServerStep)
                    {
                        ServerFrameMessage frame = ServerFrameFor(mySeat, nextServerStep, events);
                        events = new ServerFrameMessage();
                        if (frame == null || host)
                        {
                            continue; // l'hôte reçoit moins qu'un non-hôte (pas de robots) : seul le non-hôte est mesuré
                        }

                        byte[] payload = MatchCodec.Encode(frame);
                        usage.Received += ReceivedEnvelope(17, payload.Length);
                        usage.Frames++;
                        socket.Receive(17, payload);
                        while (transport.TryReceive(out ReceivedMatchMessage m))
                        {
                            entities.Receive(m.Message, nextServerStep + 0.05); // 50 ms de latence, sans gigue
                            if (m.Message is ServerFrameMessage resolved)
                            {
                                Keep(resolved);
                            }
                        }
                    }

                    for (; !host && nextRender <= t; nextRender += 1.0 / 60)
                    {
                        robotFrames += entities.Robots.Sample(nextRender, views);
                        robotExtrapolated += views.Count(v => v.Extrapolated);
                        foreach (uint seat in entities.Teammates.Seats)
                        {
                            if (entities.Teammates.TrySample(seat, nextRender, out TeammateView view))
                            {
                                mateFrames++;
                                mateExtrapolated += view.Extrapolated ? 1 : 0;
                            }
                        }
                    }

                    clock.Advance(SimStep);
                }

                usage.Sent = socket.Sent.Sum(s => RealtimeEnvelope.MatchDataSend(MatchId, s.OpCode, s.Payload, false).Length);
                foreach (var g in socket.Sent.GroupBy(s => s.OpCode))
                {
                    TestContext.WriteLine($"  envoi {g.Key} : {g.Count()} messages, charge moyenne {g.Average(s => s.Payload.Length):F0} o");
                }

                usage.Unresolved = transport.UnresolvedDeltas;
                usage.Rejected = transport.RejectedMessages;
                usage.ExtrapolatedRobots = robotFrames == 0 ? 0 : (double)robotExtrapolated / robotFrames;
                usage.ExtrapolatedTeammates = mateFrames == 0 ? 0 : (double)mateExtrapolated / mateFrames;
                usage.RebuiltRobots.AddRange(_rebuiltRobots.Values.OrderBy(r => r.RobotId).Select(Describe));
                usage.RebuiltSeats.AddRange(_rebuiltSeats.Values.OrderBy(p => p.Seat).Select(Describe));
                return usage;
            }

            private readonly Dictionary<uint, CompactRobotPoseData> _rebuiltRobots = new Dictionary<uint, CompactRobotPoseData>();
            private readonly Dictionary<uint, PlayerStateMessage> _rebuiltSeats = new Dictionary<uint, PlayerStateMessage>();

            /// <summary>Dernières poses absolues que le transport du client a reconstruites.</summary>
            private void Keep(ServerFrameMessage frame)
            {
                foreach (PlayerStateMessage p in frame.Players)
                {
                    _rebuiltSeats[p.Seat] = p;
                }

                foreach (CompactRobotPoseData r in frame.Robots?.Robots ?? Array.Empty<CompactRobotPoseData>())
                {
                    _rebuiltRobots[r.RobotId] = r;
                }
            }

            /// <summary>
            /// Ce que le serveur envoie à <paramref name="seat"/> au pas de date <paramref name="now"/> :
            /// les poses des coéquipiers arrivées depuis le pas précédent (chacun envoie à 10 Hz, en
            /// phase décalée de 23 ms), les robots de l'hôte arrivés depuis le pas précédent, en
            /// variations depuis ce qui a été envoyé à ce client (tous toutes les 5 s), et les
            /// événements du pas. Null quand il n'y a rien de nouveau.
            /// </summary>
            private ServerFrameMessage ServerFrameFor(uint seat, double now, ServerFrameMessage events)
            {
                var frame = new ServerFrameMessage
                {
                    Tick = (uint)Math.Round(now * 15), FireIntents = events.FireIntents, RobotsDamaged = events.RobotsDamaged, Kills = events.Kills,
                    Scores = events.Scores,
                };
                var players = new List<PlayerStateMessage>();
                var playerDeltas = new List<PlayerDeltaData>();
                for (uint other = 1; other <= 4; other++)
                {
                    double? sentAt = LastSendSince(now, (other - 1) * 0.023);
                    if (other == seat || sentAt == null)
                    {
                        continue;
                    }

                    var state = new PlayerStateMessage
                    {
                        Seat = other, Tick = (uint)Math.Round(sentAt.Value * 30), Weapon = WeaponId.AssaultRifle, PositionCm = Compact.ToCompact(Walk(other, sentAt.Value)),
                    };
                    (state.YawCdeg, state.PitchCdeg) = Compact.YawPitch(Look(other, sentAt.Value));
                    if (_sentSeats.TryGetValue(other, out PlayerStateMessage last))
                    {
                        playerDeltas.Add(new PlayerDeltaData
                        {
                            Seat = other, Dtick = state.Tick - last.Tick, DxCm = state.PositionCm.XCm - last.PositionCm.XCm, DyCm = state.PositionCm.YCm - last.PositionCm.YCm,
                            DzCm = state.PositionCm.ZCm - last.PositionCm.ZCm, DyawCdeg = state.YawCdeg - last.YawCdeg, DpitchCdeg = state.PitchCdeg - last.PitchCdeg,
                        });
                    }
                    else
                    {
                        players.Add(state);
                    }

                    _sentSeats[other] = state;
                }

                double? hostSent = seat == 1 ? null : LastSendSince(now, 0.011);
                if (hostSent != null)
                {
                    bool full = _sentRobots.Count == 0 || Math.Floor(hostSent.Value / 5) != Math.Floor((hostSent.Value - 0.1) / 5);
                    var absolute = new List<CompactRobotPoseData>();
                    var deltas = new List<RobotDeltaData>();
                    foreach (CompactRobotPoseData robot in Robots(hostSent.Value).Select(r => Compact.FromPose(r, r.TargetSeat)))
                    {
                        if (full)
                        {
                            absolute.Add(robot);
                        }
                        else if (Compact.Between(_sentRobots[robot.RobotId], robot) is RobotDeltaData d)
                        {
                            deltas.Add(d);
                        }

                        _sentRobots[robot.RobotId] = robot;
                    }

                    if (full || deltas.Count > 0)
                    {
                        frame.Robots = new CompactRobotSnapshotMessage { Tick = (uint)Math.Round(hostSent.Value * 30), Robots = absolute, Deltas = deltas, Full = full };
                    }
                }

                frame.Players = players;
                frame.PlayerDeltas = playerDeltas;
                bool empty = players.Count + playerDeltas.Count + frame.FireIntents.Count + frame.RobotsDamaged.Count + frame.Kills.Count + frame.Scores.Count == 0;
                return empty && frame.Robots == null ? null : frame;
            }

            /// <summary>Date du dernier envoi à 10 Hz (phase <paramref name="phase"/>) arrivé dans ]now − 1/15, now], null sinon.</summary>
            private static double? LastSendSince(double now, double phase)
            {
                double last = (Math.Floor(((now - phase) * 10) + 1e-9) / 10) + phase;
                return last > now - ServerStep + 1e-9 && last >= 0 ? last : (double?)null;
            }

            /// <summary>Douze robots selon l'annexe A : 6 marchent jusqu'à 2,4 m/s sans viser, 2 visent immobiles, 4 à couvert.</summary>
            private static IEnumerable<RobotPoseData> Robots(double t)
            {
                for (uint id = 1; id <= 12; id++)
                {
                    bool moving = id % 2 == 0;
                    bool aiming = id == 1 || id == 3;
                    double phase = (t + id) % 1.2;
                    yield return new RobotPoseData
                    {
                        RobotId = id,
                        Position = moving ? Walk(id + 4, t) : new Vector3(id, 0, -id),
                        Yaw = moving ? (float)((0.8 * t) + id) : 0.5f * id,
                        State = moving ? RobotState.Advancing : aiming ? (phase < 1 ? RobotState.Aiming : RobotState.Firing) : RobotState.InCover,
                        AimProgress = aiming && phase < 1 ? (float)phase : 0,
                        TargetSeat = aiming ? (id % 4) + 1 : 0,
                    };
                }
            }

            /// <summary>Marche en cercle de 3 m de rayon : 2,4 m/s pour un robot, 1,2 m/s pour un joueur.</summary>
            private static Vector3 Walk(uint who, double t)
            {
                double w = who > 4 ? 0.8 : 0.4;
                return new Vector3((float)(3 * Math.Sin((w * t) + who)), who > 4 ? 0 : 1.4f + (0.05f * (float)Math.Sin(2 * t)), (float)(3 * Math.Cos((w * t) + who)));
            }

            /// <summary>Regard qui balaie environ 70°/s en lacet, et un peu en tangage.</summary>
            private static Quaternion Look(uint who, double t) =>
                Quaternion.CreateFromYawPitchRoll((float)((1.2 * Math.Sin(t + who)) + who), (float)(0.2 * Math.Sin(0.7 * t)), 0.02f);

            private static string Describe(CompactRobotPoseData r) => $"{r.RobotId}:{r.XCm},{r.YCm},{r.ZCm},{r.YawCdeg},{r.State},{r.TargetSeat},{r.AimProgress}";

            private static string Describe(PlayerStateMessage p) => $"{p.Seat}:{p.Tick},{p.PositionCm.XCm},{p.PositionCm.YCm},{p.PositionCm.ZCm},{p.YawCdeg},{p.PitchCdeg}";
        }
    }
}
