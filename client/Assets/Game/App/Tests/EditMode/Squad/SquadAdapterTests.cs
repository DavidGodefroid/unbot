using System.Collections.Generic;
using System.Numerics;
using Game.AR.Coloc;
using Game.Core.Contracts;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>
    /// Adaptateurs entre <c>Game.AR</c>, <c>Game.Net</c> et la logique d'escouade de <c>Game.App</c>.
    /// Hors de <c>Core/</c> : ils dépendent de <c>Game.Net</c> et de <c>Game.AR</c>, que
    /// <c>tools/check.sh app</c> ne lie pas. Joués par le Test Runner de Unity (non vérifié) et, pendant
    /// l'écriture, par un projet .NET jetable qui liait ces assemblies pures.
    /// </summary>
    public sealed class SquadAdapterTests
    {
        private const string Match = "0f8fad5b-d9cb-469f-a165-70867728950e.unbot1";

        [Test]
        public void Links_are_decoded_by_qr_payload_only()
        {
            var decoder = new QrPayloadLinkDecoder();
            string join = new QrPayload(Match, "AbC-123_xyz").Encode();
            Assert.AreEqual(SquadLinkStatus.Valid, decoder.TryDecode(join, out SquadLink link));
            Assert.AreEqual(SquadLinkKind.Join, link.Kind);
            Assert.AreEqual(Match, link.MatchId);
            Assert.AreEqual("AbC-123_xyz", link.JoinToken);

            Assert.AreEqual(SquadLinkStatus.Valid, decoder.TryDecode(QrPayload.Resync(Match).Encode(), out link));
            Assert.AreEqual(SquadLinkKind.Resync, link.Kind);
            Assert.AreEqual(string.Empty, link.JoinToken);

            Assert.AreEqual(SquadLinkStatus.Foreign, decoder.TryDecode("https://example.org/", out _));
            Assert.AreEqual(SquadLinkStatus.UnsupportedVersion, decoder.TryDecode("unbot://squad/2/" + Match + "/abc", out _));
            Assert.AreEqual(SquadLinkStatus.Malformed, decoder.TryDecode("unbot://squad/1/" + Match + "/a b", out _));
            Assert.AreEqual(SquadLinkStatus.Foreign, decoder.TryDecode(null, out _));
        }

        [Test]
        public void The_router_never_spends_a_token_for_a_real_resync_code()
        {
            var router = new SquadLinkRouter(new QrPayloadLinkDecoder());
            var target = new SquadLinkRouterTests.FakeTarget { MatchId = Match, Member = true };
            router.Offer(QrPayload.Resync(Match).Encode());
            Assert.AreEqual(SquadLinkOutcome.Resynced, router.Update(true, target));
            CollectionAssert.AreEqual(new[] { "resync" }, target.Calls);
        }

        [Test]
        public void Interpolated_robots_keep_their_squad_pose_and_aim_from_0_to_1()
        {
            var remote = new RemoteEntitiesSquadRemote();
            for (uint tick = 30; tick <= 60; tick += 3)
            {
                remote.Receive(new ServerFrameMessage { Tick = tick / 2, Robots = Snapshot(tick) }, tick / 30.0);
            }

            var robots = new List<SquadRobotPose>();
            Assert.AreEqual(1, remote.SampleRobots(2.0, robots));
            SquadRobotPose robot = robots[0];
            Assert.AreEqual(4u, robot.RobotId);
            Assert.AreEqual(RobotState.Aiming, robot.State);
            Assert.AreEqual(2u, robot.TargetSeat);
            Assert.AreEqual(1f, robot.AimProgress, 1e-6f);
            Assert.Less(Vector3.Distance(new Vector3(0.6375f, 0, 2.25f), robot.Position), 0.02f, "rendu 150 ms en retard : pas 55,5");
            Assert.AreEqual(0.5f, robot.Yaw, 1e-3f);
        }

        [Test]
        public void Teammates_are_sampled_in_the_squad_frame()
        {
            var remote = new RemoteEntitiesSquadRemote();
            for (uint tick = 30; tick <= 60; tick += 3)
            {
                var state = new PlayerStateMessage { Tick = tick, Seat = 3, Position = new Vector3(1, 1.6f, 2) };
                remote.Receive(new ServerFrameMessage { Tick = tick / 2, Players = new[] { state } }, tick / 30.0);
            }

            Assert.IsTrue(remote.TrySampleTeammate(3, 2.0, out Vector3 position));
            Assert.Less(Vector3.Distance(new Vector3(1, 1.6f, 2), position), 1e-3f);
            Assert.IsFalse(remote.TrySampleTeammate(2, 2.0, out _));
        }

        [TestCase(ColocalizationStep.Idle, SquadAlignStep.Idle)]
        [TestCase(ColocalizationStep.WaitingForCode, SquadAlignStep.WaitingForCode)]
        [TestCase(ColocalizationStep.WaitingForStillHost, SquadAlignStep.WaitingForStillHost)]
        [TestCase(ColocalizationStep.Observing, SquadAlignStep.Observing)]
        [TestCase(ColocalizationStep.Aligned, SquadAlignStep.Aligned)]
        [TestCase(ColocalizationStep.TimedOut, SquadAlignStep.TimedOut)]
        public void Alignment_steps_map_one_to_one(ColocalizationStep step, SquadAlignStep expected)
        {
            Assert.AreEqual(expected, SquadAlignSteps.Of(step));
        }

        private static CompactRobotSnapshotMessage Snapshot(uint tick) => new CompactRobotSnapshotMessage
        {
            Tick = tick, Full = true,
            Robots = new[]
            {
                new CompactRobotPoseData { RobotId = 4, XCm = (int)(tick * 2.5f) - 75, ZCm = 225, YawCdeg = 2865, State = RobotState.Aiming, TargetSeat = 2, AimProgress = 255 },
            },
        };
    }
}
