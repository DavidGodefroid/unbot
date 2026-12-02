using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Un joueur d'escouade qui ne joue pas (section 7 : pause de sécurité ou du joueur ; section 5 : invité
    /// pas encore aligné) n'envoie ni tir ni pose active : sa pose part avec le statut <c>PAUSED</c> du
    /// contrat, à la dernière position jouée, et le transport continue d'être vidé et envoyé.
    /// </summary>
    public sealed class SquadPauseTests
    {
        private static readonly Vector3 Eye = new Vector3(-0.5f, 1.6f, -3.2f);

        [Test]
        public void A_paused_player_neither_shoots_nor_sends_an_active_pose_but_keeps_the_match_flowing()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.InCover, 0, 0f));
            Vector3 center = RobotBody.CenterOf(SessionRig.Balance.Robots[RobotType.Soldier], new Vector3(0, 0, 2));
            rig.Step(Aim(Eye, center));
            Vector3 played = rig.Match.SentOf<PlayerStateMessage>().Last().Position;

            rig.Session.Paused = true;
            int updates = rig.Match.Updates;
            rig.Arrive(new ServerFrameMessage { Kills = new[] { new KillConfirmedMessage { RobotId = 2, BySeat = 1 } } });
            rig.Step(Aim(Eye + new Vector3(1f, 0, 0), center), new WeaponInput(true, true));

            Assert.IsEmpty(rig.Match.SentOf<ShotClaimMessage>(), "aucun tir en pause");
            Assert.IsNull(rig.Session.LastShot);
            PlayerStateMessage paused = rig.Match.SentOf<PlayerStateMessage>().Last();
            Assert.AreEqual(PlayerStatus.Paused, paused.Status);
            Assert.AreEqual(played, paused.Position, "la pose ne suit plus la caméra");
            Assert.AreEqual(updates + 1, rig.Match.Updates, "le transport envoie toujours");
            Assert.AreEqual(0, rig.Session.State.RobotHealth[2], "et reçoit toujours");

            rig.Session.Paused = false;
            rig.Step(Aim(Eye, center), new WeaponInput(true, true));
            Assert.AreEqual(PlayerStatus.Alive, rig.Match.SentOf<PlayerStateMessage>().Last().Status);
            Assert.AreEqual(1, rig.Match.SentOf<ShotClaimMessage>().Count, "la reprise rend le tir");
        }

        [Test]
        public void A_paused_player_does_not_answer_robot_shots_that_the_server_would_ignore()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            rig.Session.Paused = true;
            rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1) } });
            rig.Step(Standing());
            Assert.IsEmpty(rig.Match.SentOf<DamageReportMessage>(), "le serveur n'inflige rien à un joueur PAUSED");
            Assert.IsEmpty(rig.Session.IncomingShots, "ni son ni flèche pour un tir sans effet");

            rig.Session.Paused = false;
            rig.Step(Standing());
            Assert.IsEmpty(rig.Match.SentOf<DamageReportMessage>(), "le tir reçu en pause est oublié, pas rejoué à la reprise");
            rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 2) } });
            rig.Step(Standing());
            Assert.AreEqual(2u, rig.Match.SentOf<DamageReportMessage>().Single().ShotSeq, "en jeu, il répond");
        }

        [Test]
        public void A_guest_not_yet_aligned_does_not_answer_robot_shots()
        {
            var frame = new YawFrame(0.52f, new Vector3(2f, 0, -1f)) { State = ColocalizationState.Aligning };
            var rig = new Rig(frame);
            rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1) } });
            rig.Step(Standing());
            Assert.IsEmpty(rig.Match.SentOf<DamageReportMessage>(), "une ligne de vue dans un repère faux ne vaut rien");
        }

        [Test]
        public void A_member_promoted_before_its_alignment_simulates_nothing_until_aligned()
        {
            var frame = new YawFrame(1.1f, new Vector3(-3f, 0, 2.5f)) { State = ColocalizationState.Aligning };
            var rig = new Rig(frame, "u2");
            rig.Match.Disconnected.Add(1);
            var last = new RobotSnapshotMessage { Robots = new[] { new RobotPoseData { RobotId = 1, Position = new Vector3(0, 0, 2), State = RobotState.InCover } } };
            rig.Arrive(new HostMigrationMessage { NewHostSeat = 2, NewHostUserId = "u2", LastSnapshot = last });
            rig.Match.SetHost("u2");
            rig.Step(Standing());
            rig.Step(Standing());
            rig.Step(Standing());
            Assert.IsFalse(rig.Session.IsHost, "des robots placés dans un repère faux seraient vus ailleurs par tous");
            Assert.IsTrue(rig.Session.HostAwaitingFrame);
            Assert.IsEmpty(rig.Match.SentOf<RobotSnapshotMessage>());
            Assert.IsEmpty(rig.Match.SentOf<PlacementReportMessage>());

            frame.State = ColocalizationState.Aligned;
            rig.Step(Standing());
            Assert.IsTrue(rig.Session.IsHost, "aligné : il reprend les robots");
            Assert.IsFalse(rig.Session.HostAwaitingFrame);
            Assert.AreEqual(1, rig.Session.Resumed, "depuis le dernier instantané");
            Assert.IsNotEmpty(rig.Match.SentOf<RobotSnapshotMessage>());
        }

        [Test]
        public void A_guest_plays_only_once_aligned()
        {
            var frame = new YawFrame(0.52f, new Vector3(2f, 0, -1f)) { State = ColocalizationState.Aligning };
            var rig = new Rig(frame);
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.InCover, 0, 0f));
            Vector3 center = RobotBody.CenterOf(SessionRig.Balance.Robots[RobotType.Soldier], new Vector3(0, 0, 2));
            rig.Step(Aim(Eye, center), new WeaponInput(true, true));

            Assert.IsFalse(rig.Session.Playing);
            Assert.IsEmpty(rig.Match.SentOf<ShotClaimMessage>(), "repère non aligné : aucun tir");
            PlayerStateMessage waiting = rig.Match.SentOf<PlayerStateMessage>().Single();
            Assert.AreEqual(PlayerStatus.Paused, waiting.Status);
            Assert.AreEqual(Vector3.Zero, waiting.Position, "aucune position jouée encore");
            Assert.AreEqual(1, rig.Session.Robots.Count, "les robots s'affichent déjà");

            frame.State = ColocalizationState.Aligned;
            rig.Step(Aim(Eye, center), new WeaponInput(true, true));
            Assert.IsTrue(rig.Session.Playing);
            Assert.AreEqual(1, rig.Match.SentOf<ShotClaimMessage>().Count);
            Assert.Less(Vector3.Distance(Eye, rig.Match.SentOf<PlayerStateMessage>().Last().Position), 1e-4f);
        }

        [Test]
        public void A_downed_player_in_pause_keeps_the_status_of_the_server()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 2, RemainingMs = 45000 } } });
            rig.Session.Paused = true;
            rig.Step(Standing());
            Assert.AreEqual(PlayerStatus.Downed, rig.Match.SentOf<PlayerStateMessage>().Last().Status);
        }

        [Test]
        public void A_promoted_host_gives_its_robots_its_moving_camera_in_the_squad_frame()
        {
            var frame = new YawFrame(1.1f, new Vector3(-3f, 0, 2.5f));
            var rig = new Rig(frame, "u2");
            rig.Match.Disconnected.Add(1);
            rig.Arrive(new HostMigrationMessage { NewHostSeat = 2, NewHostUserId = "u2" });
            rig.Match.SetHost("u2");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            Vector3 first = new Vector3(-0.5f, 1.6f, -3.2f);
            rig.Step(Aim(first, Vector3.Zero));
            Assert.IsTrue(rig.Session.IsHost);
            SquadSeatStateView(rig, first);

            Vector3 moved = new Vector3(2.5f, 1.6f, -1f);
            rig.Step(Aim(moved, Vector3.Zero));
            SquadSeatStateView(rig, moved);

            rig.Session.Paused = true;
            rig.Step(Aim(new Vector3(4f, 1.6f, 0f), Vector3.Zero));
            Game.Core.Simulation.SquadSeatState own = rig.Session.HostSeats.Single(s => s.Seat == 2);
            Assert.AreEqual(PlayerStatus.Paused, own.Status, "les robots de l'hôte ne visent pas l'hôte en pause");
            Assert.Less(Vector3.Distance(moved, own.CameraPosition), 1e-4f, "dernière position jouée");
        }

        private static void SquadSeatStateView(Rig rig, Vector3 squadEye)
        {
            Game.Core.Simulation.SquadSeatState own = rig.Session.HostSeats.Single(s => s.Seat == 2);
            Assert.AreEqual(PlayerStatus.Alive, own.Status);
            Assert.Less(Vector3.Distance(squadEye, own.CameraPosition), 1e-4f, "caméra de l'hôte dans le repère de l'escouade, pas le local");
        }
    }
}
