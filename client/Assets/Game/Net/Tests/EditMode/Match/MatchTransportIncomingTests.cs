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
    /// <summary>Réception de l'ADR 0010 : trames remises en poses absolues, sièges et hôte par SquadRoster.</summary>
    public sealed class MatchTransportIncomingTests
    {
        private const string Me = "11111111-1111-4111-8111-111111111111";
        private const string Other = "22222222-2222-4222-8222-222222222222";

        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;
        private List<(string Host, bool Local)> _hosts;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(10);
            _socket = new FakeMatchSocket(Me, Other);
            _transport = new MatchTransport(_socket, _clock);
            _hosts = new List<(string, bool)>();
            _transport.HostChanged += (host, local) => _hosts.Add((host, local));
            _transport.JoinAsync("m1", CancellationToken.None).GetAwaiter().GetResult();
        }

        [Test]
        public void RobotVariationsAreAppliedToTheLastPoseOfTheConnection()
        {
            Receive(Robots(full: true, absolute: new[] { Robot(1, 100, 9000), Robot(2, 0, 0) }));
            Receive(Robots(deltas: new RobotDeltaData { RobotId = 1, DxCm = 7, DyawCdeg = -200, State = RobotState.Aiming }));
            Receive(Robots(deltas: new RobotDeltaData { RobotId = 1, DxCm = 3 }));

            CompactRobotSnapshotMessage last = Frames().Last().Robots;
            Assert.IsEmpty(last.Deltas, "remis en poses absolues");
            CompactRobotPoseData robot = last.Robots.Single();
            Assert.AreEqual((110, 8800, RobotState.Aiming), (robot.XCm, robot.YawCdeg, robot.State), "état gardé quand la variation ne le porte pas");
            Assert.AreEqual(0, _transport.UnresolvedDeltas);
        }

        [Test]
        public void FullFrameReplacesTheBasesAndUnknownRobotsAreCounted()
        {
            Receive(Robots(full: true, absolute: new[] { Robot(1, 0, 0), Robot(2, 0, 0) }));
            Receive(Robots(full: true, absolute: new[] { Robot(1, 50, 0) }));
            Receive(Robots(deltas: new[] { new RobotDeltaData { RobotId = 2, DxCm = 1 }, new RobotDeltaData { RobotId = 1, DxCm = 1 } }));

            Assert.AreEqual(1, _transport.UnresolvedDeltas, "robot 2 absent de la dernière trame complète");
            Assert.AreEqual(51, Frames().Last().Robots.Robots.Single().XCm);
        }

        [Test]
        public void BasesAreResetAtEachConnection()
        {
            Receive(Robots(full: true, absolute: new[] { Robot(1, 0, 0) }));
            Receive(new ServerFrameMessage { Players = new[] { Pose(2, 30, 0) } });
            _socket.Drop();
            _clock.Advance(1);
            _transport.Update();
            Assert.AreEqual(MatchConnectionState.Connected, _transport.State);

            Receive(new ServerFrameMessage
            {
                Robots = Robots(deltas: new RobotDeltaData { RobotId = 1, DxCm = 1 }).Robots,
                PlayerDeltas = new[] { new PlayerDeltaData { Seat = 2, Dtick = 3 } },
            });
            Assert.AreEqual(2, _transport.UnresolvedDeltas, "une reprise repart d'un envoi complet et d'une pose absolue");
        }

        [Test]
        public void TeammateVariationsGiveAbsoluteCompactAndFloatPoses()
        {
            Receive(new ServerFrameMessage { Players = new[] { Pose(2, 100, 9000) } });
            PlayerStateMessage first = Frames().Last().Players.Single();
            Assert.AreEqual(new Vector3(1, 1.5f, 0), first.Position);
            Assert.AreEqual(9000, Compact.YawPitch(first.Rotation).YawCdeg, 1);

            Receive(new ServerFrameMessage
            {
                PlayerDeltas = new[]
                {
                    new PlayerDeltaData { Seat = 2, Dtick = 3, DxCm = -20, DyawCdeg = 500, DpitchCdeg = -100, Status = PlayerStatus.Downed, InCover = false },
                    new PlayerDeltaData { Seat = 4, Dtick = 3 },
                },
            });
            ServerFrameMessage frame = Frames().Last();
            Assert.IsEmpty(frame.PlayerDeltas);
            PlayerStateMessage next = frame.Players.Single();
            Assert.AreEqual((2u, 43u, 80, 9500, -100), (next.Seat, next.Tick, next.PositionCm.XCm, next.YawCdeg, next.PitchCdeg));
            Assert.AreEqual((WeaponId.AssaultRifle, PlayerStatus.Downed, false), (next.Weapon, next.Status, next.InCover), "arme gardée, état et couverture changés");
            Assert.AreEqual(0.8f, next.Position.X, 1e-6f);
            Assert.AreEqual(1, _transport.UnresolvedDeltas, "siège 4 sans pose de base");
        }

        [Test]
        public void RosterGivesSeatsAndHost()
        {
            Receive(Roster(host: 2));
            Assert.AreEqual(Other, _transport.HostUserId);
            Assert.IsEmpty(_hosts, "levé par Update, pas sur le thread du socket");
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (Other, false) }, _hosts);
            Assert.AreEqual((1u, 2u, Other), (_transport.LocalSeat, _transport.SeatOf(Other), _transport.UserOfSeat(2)));
            Assert.AreEqual(string.Empty, _transport.UserOfSeat(3));

            Receive(Roster(host: 2));
            _transport.Update();
            Assert.AreEqual(1, _hosts.Count, "même hôte : pas d'événement");

            Receive(new HostMigrationMessage { NewHostSeat = 1 });
            Assert.AreEqual(Me, _transport.HostUserId, "hôte désigné par son siège");
            Assert.IsTrue(_transport.IsLocalHost);
            var received = new List<IMatchMessage>();
            while (_transport.TryReceive(out ReceivedMatchMessage m))
            {
                received.Add(m.Message);
            }

            Assert.AreEqual(Me, received.OfType<HostMigrationMessage>().Single().NewHostUserId, "identifiant rempli pour la simulation");
        }

        [Test]
        public void HostIsKnownAgainAfterAResumeOnceTheRosterArrives()
        {
            Receive(Roster(host: 1));
            Assert.IsTrue(_transport.IsLocalHost);
            _socket.Drop();
            _clock.Advance(1);
            _transport.Update();
            Assert.AreEqual(string.Empty, _transport.HostUserId, "oublié à la reprise");

            Receive(Roster(host: 1)); // ADR 0010 : envoyé d'abord à l'entrant, reprise comprise
            Assert.IsTrue(_transport.IsLocalHost);
            _transport.Update();
            CollectionAssert.AreEqual(new[] { (Me, true), (string.Empty, false), (Me, true) }, _hosts);
        }

        [Test]
        public void EventUsersAndTargetSeatsComeFromTheRoster()
        {
            Receive(Roster(host: 1));
            Receive(new ServerFrameMessage
            {
                FireIntents = new[] { new RobotFireIntentMessage { RobotId = 1, TargetSeat = 2 } },
                RobotsDamaged = new[] { new RobotDamagedMessage { RobotId = 1, BySeat = 1 } },
                Kills = new[] { new KillConfirmedMessage { RobotId = 1, BySeat = 2, AssistSeats = new uint[] { 1, 3 } } },
                Scores = new[] { new ScoreUpdateMessage { Seat = 1 } },
                Downed = new[] { new DownedStateMessage { Seat = 2, ReviverSeat = 1 } },
            });
            ServerFrameMessage f = Frames().Last();
            Assert.AreEqual((Other, Me), (f.FireIntents[0].TargetUserId, f.RobotsDamaged[0].ByUserId));
            Assert.AreEqual(Other, f.Kills[0].ByUserId);
            CollectionAssert.AreEqual(new[] { Me }, f.Kills[0].AssistUserIds, "siège 3 inconnu du roster : pas d'identifiant vide");
            CollectionAssert.AreEqual(new uint[] { 1, 3 }, f.Kills[0].AssistSeats, "les sièges restent tous");
            Assert.AreEqual((Me, Other, Me), (f.Scores[0].UserId, f.Downed[0].UserId, f.Downed[0].ReviverUserId));

            _clock.Advance(1);
            _transport.Send(new RobotSnapshotMessage { Robots = new[] { new RobotPoseData { RobotId = 1, TargetUserId = Other } } });
            _transport.Update();
            Assert.AreEqual(2u, _socket.SentFrames().Last().Robots.Robots[0].TargetSeat, "siège visé tiré du roster sans SeatOfUser");
        }

        private static CompactRobotPoseData Robot(uint id, int x, int yaw) => new CompactRobotPoseData { RobotId = id, XCm = x, YawCdeg = yaw, State = RobotState.Advancing };

        private static ServerFrameMessage Robots(bool full = false, CompactRobotPoseData[] absolute = null, params RobotDeltaData[] deltas) => new ServerFrameMessage
        {
            Robots = new CompactRobotSnapshotMessage { Full = full, Robots = absolute ?? new CompactRobotPoseData[0], Deltas = deltas },
        };

        private static PlayerStateMessage Pose(uint seat, int x, int yaw) => new PlayerStateMessage
        {
            Seat = seat, Tick = 40, Weapon = WeaponId.AssaultRifle, InCover = true, PositionCm = new CompactVec3Data { XCm = x, YCm = 150 }, YawCdeg = yaw,
        };

        private static SquadRosterMessage Roster(uint host) => new SquadRosterMessage
        {
            Seats = new[] { new SeatAssignmentData { Seat = 1, UserId = Me, Connected = true }, new SeatAssignmentData { Seat = 2, UserId = Other, Connected = true } },
            HostSeat = host,
        };

        private void Receive(IMatchMessage message) => _socket.Receive(message);

        private List<ServerFrameMessage> Frames()
        {
            var frames = new List<ServerFrameMessage>();
            while (_transport.TryReceive(out ReceivedMatchMessage m))
            {
                if (m.Message is ServerFrameMessage f)
                {
                    frames.Add(f);
                }
            }

            return frames;
        }
    }
}
