using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Presentation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Flèches de menace, sons et haptique des tirs reçus en escouade, par le <see cref="FeedbackRouter"/>
    /// et les <see cref="ThreatIndicators"/> du solo : tir de robot réduit sur haut-parleur (ADR 0009), dégât
    /// du serveur avec sa flèche blanche, visée sur ce joueur doublée d'une flèche rouge, rien en pause.
    /// </summary>
    public sealed class SquadFeedbackTests
    {
        private static readonly YawFrame Guest = new YawFrame(0.52f, new Vector3(2f, 0, -1f));
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);
        private static readonly Vector3 Behind = new Vector3(-0.5f, 0f, -3.9f);

        [Test]
        public void A_robot_shot_sounds_quieter_on_speaker_and_the_server_damage_points_back_at_its_muzzle()
        {
            var t = new Rig2();
            t.Rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.Firing, 2, 1f));
            t.Rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1) } });
            t.Step();
            FeedbackCue shot = t.Cues.Single(c => c.Sound == SoundCue.RobotShot);
            Assert.AreEqual(SessionRig.Balance.Safety.SpeakerVolumeFactor, shot.Volume, 1e-6f, "un tir de robot est un tir (ADR 0009)");
            Assert.IsTrue(shot.Spatial);
            Assert.Less(Vector3.Distance(Guest.SquadToLocal(Muzzle), shot.Position), 1e-4f);
            Assert.AreEqual(RobotType.Soldier, shot.Robot);
            Assert.IsFalse(t.Cues.Any(c => c.Sound == SoundCue.PlayerDamaged), "le dégât vient du serveur");

            t.Rig.Arrive(new ServerFrameMessage { Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 94 } } });
            t.Step();
            FeedbackCue hurt = t.Cues.Single(c => c.Sound == SoundCue.PlayerDamaged);
            Assert.AreEqual(HapticPattern.Strong, hurt.Haptic);
            ThreatArrow white = t.Threats.Arrows.Single();
            Assert.AreEqual((ThreatArrowKind.Damage, 1u), (white.Kind, white.RobotId));
        }

        [Test]
        public void A_blocked_shot_sounds_but_leaves_no_white_arrow()
        {
            var t = new Rig2();
            t.Rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1) } });
            t.Step(Crouched());
            Assert.AreEqual(1, t.Cues.Count(c => c.Sound == SoundCue.RobotShot));
            t.Rig.Arrive(new ServerFrameMessage { Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 100 } } });
            t.Step(Crouched());
            Assert.IsEmpty(t.Threats.Arrows);
            Assert.IsFalse(t.Cues.Any(c => c.Haptic == HapticPattern.Strong));

            t.Rig.Arrive(new ServerFrameMessage { Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 90 } } });
            t.Step(Crouched());
            Assert.AreEqual(1, t.Cues.Count(c => c.Haptic == HapticPattern.Strong), "un dégât du serveur se sent toujours");
            Assert.IsEmpty(t.Threats.Arrows, "sans tir non bloqué connu, aucune direction à montrer");
        }

        [Test]
        public void Only_a_robot_aiming_at_this_player_gets_its_aim_sound_and_red_arrow()
        {
            var t = new Rig2();
            t.Rig.Remote.Robots.Add(new SquadRobotPose(1, Behind, 0f, RobotState.Aiming, 2, 0.4f));
            t.Rig.Remote.Robots.Add(new SquadRobotPose(2, new Vector3(1f, 0f, 2f), 0f, RobotState.Aiming, 1, 0.4f));
            t.Step();
            ThreatArrow red = t.Threats.Arrows.Single();
            Assert.AreEqual((ThreatArrowKind.Aiming, 1u, 0.4f), (red.Kind, red.RobotId, red.Strength), "hors champ, derrière le joueur");
            FeedbackCue aim = t.Cues.Single(c => c.Sound == SoundCue.RobotAim);
            Assert.AreEqual(1u, aim.RobotId, "le robot qui vise un coéquipier ne sonne pas ici");
            Assert.AreEqual(SessionRig.Balance.Robots[RobotType.Soldier].AimTimeSeconds, aim.Seconds);
            t.Step();
            Assert.AreEqual(1, t.Cues.Count(c => c.Sound == SoundCue.RobotAim), "un son par visée");

            t.Rig.Remote.Robots[0] = new SquadRobotPose(1, Behind, 0f, RobotState.InCover, 0, 0f);
            t.Step();
            Assert.AreEqual(1u, t.Cues.Single(c => c.Sound == SoundCue.RobotAimStopped).RobotId, "visée interrompue : son coupé");
            Assert.IsEmpty(t.Threats.Arrows);
        }

        [Test]
        public void In_pause_aims_go_silent_and_no_arrow_is_shown()
        {
            var t = new Rig2();
            t.Rig.Remote.Robots.Add(new SquadRobotPose(1, Behind, 0f, RobotState.Aiming, 2, 0.4f));
            t.Step();
            t.Rig.Session.Paused = true;
            t.Rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1) } });
            t.Step();
            Assert.AreEqual(1u, t.Cues.Single(c => c.Sound == SoundCue.RobotAimStopped).RobotId);
            Assert.IsEmpty(t.Threats.Arrows);
            Assert.IsFalse(t.Cues.Any(c => c.Sound == SoundCue.RobotShot), "tir sans réponse en pause : muet");
        }

        [Test]
        public void Going_down_pulses_twice_and_clears_the_white_arrows()
        {
            var t = new Rig2();
            t.Rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1) } });
            t.Step();
            t.Rig.Arrive(new ServerFrameMessage { Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 50 } } });
            t.Step();
            Assert.AreEqual(1, t.Threats.Arrows.Count);
            t.Rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 2, RemainingMs = 45000 } } });
            t.Step();
            Assert.AreEqual(1, t.Cues.Count(c => c.Haptic == HapticPattern.DoublePulse));
            Assert.IsEmpty(t.Threats.Arrows);
        }

        [Test]
        public void A_feedback_step_allocates_nothing_once_the_robots_are_known()
        {
            var t = new Rig2();
            t.Rig.Remote.Robots.Add(new SquadRobotPose(1, Behind, 0f, RobotState.Aiming, 2, 0.4f));
            t.Rig.Remote.Robots.Add(new SquadRobotPose(2, new Vector3(1f, 0f, 2f), 0f, RobotState.Aiming, 1, 0.4f));
            t.Step();
            Pose camera = Guest.SquadToLocal(Standing());
            Assert.AreEqual(0L, SquadCombatHudTests.AllocatedBy(() => t.Feedback.Step(1f / 30, camera, Portrait)));
        }

        /// <summary>Une session d'escouade et son retour, sons gardés.</summary>
        private sealed class Rig2 : IFeedbackOutput
        {
            public Rig2()
            {
                Threats = new ThreatIndicators(new PresentationSettings());
                var router = new FeedbackRouter(SessionRig.Balance.Robots, SessionRig.Balance.Safety, new PlayerSettings(), this);
                Feedback = new SquadFeedback(SessionRig.Balance, Rig.Session, Threats, router);
            }

            public Rig Rig { get; } = new Rig(Guest);

            public ThreatIndicators Threats { get; }

            public SquadFeedback Feedback { get; }

            public List<FeedbackCue> Cues { get; } = new List<FeedbackCue>();

            public void Play(in FeedbackCue cue) => Cues.Add(cue);

            public void Step(Pose? squadCamera = null)
            {
                Pose camera = squadCamera ?? Standing();
                Rig.Step(camera);
                Feedback.Step(1f / 30, Guest.SquadToLocal(camera), Portrait);
            }
        }
    }
}
