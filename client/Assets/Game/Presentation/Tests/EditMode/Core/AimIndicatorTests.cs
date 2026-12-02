using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Section 7, accessibilité : « chaque signal sonore de visée est doublé d'un indicateur
    /// visuel directionnel au bord de l'écran ». Le son de visée vient de <see cref="FeedbackRouter"/>,
    /// l'indicateur de <see cref="ThreatIndicators"/> : pour chaque son de visée, un indicateur rouge
    /// du même robot, du bon côté, que le robot soit dans le cadre, sur le côté ou derrière, et
    /// même son coupé.
    /// </summary>
    public sealed class AimIndicatorTests
    {
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);

        private sealed class Recorder : IFeedbackOutput
        {
            public List<FeedbackCue> Cues { get; } = new List<FeedbackCue>();

            public void Play(in FeedbackCue cue) => Cues.Add(cue);
        }

        [TestCase(0f, 1f)]
        [TestCase(70f, 0f)]
        [TestCase(-70f, 0f)]
        [TestCase(170f, 0f)]
        [TestCase(0f, 0f)]
        public void Every_aim_sound_has_a_red_edge_indicator_on_the_side_of_its_robot(float degreesBeside, float volume)
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            var rig = new SimRig(room);
            var arrows = new ThreatIndicators(new PresentationSettings());
            var output = new Recorder();
            var router = new FeedbackRouter(SimRig.Balance.Robots, SimRig.Balance.Safety, new PlayerSettings { Volume = volume }, output);
            int aimEvents = 0;
            int checkedCues = 0;
            rig.AfterStep = events =>
            {
                Robot soldier = rig.Robot(1);
                if (soldier != null)
                {
                    // La caméra suit le robot, à un angle fixe de lui.
                    Vector3 to = soldier.Position - rig.Pose.Position;
                    float yaw = MathF.Atan2(to.X, to.Z) - (degreesBeside * MathF.PI / 180f);
                    rig.Pose.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f);
                }

                arrows.Update(rig.Sim.Robots, events, rig.Pose.Position, rig.Pose.Rotation, Portrait, (float)GameSimulation.StepSeconds);
                int before = output.Cues.Count;
                foreach (GameEvent e in events)
                {
                    aimEvents += e.Kind == GameEventKind.RobotAimStarted ? 1 : 0;
                    router.Route(e, rig.Sim.Robots);
                }

                for (int i = before; i < output.Cues.Count; i++)
                {
                    if (output.Cues[i].Sound == SoundCue.RobotAim)
                    {
                        AssertIndicator(arrows, output.Cues[i].RobotId, degreesBeside);
                        checkedCues++;
                    }
                }

                foreach (Robot robot in rig.Sim.Robots)
                {
                    if (robot.State == RobotState.Aiming)
                    {
                        AssertIndicator(arrows, robot.Id, degreesBeside);
                    }
                }
            };
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            Assert.IsTrue(rig.StepUntil(() => aimEvents >= 2, 40), "deux visées au moins");
            Assert.AreEqual(volume > 0f ? aimEvents : 0, checkedCues, "un son de visée par visée, s'il y a du son");
        }

        private static void AssertIndicator(ThreatIndicators arrows, uint robotId, float degreesBeside)
        {
            int found = 0;
            foreach (ThreatArrow arrow in arrows.Arrows)
            {
                if (arrow.RobotId != robotId || arrow.Kind == ThreatArrowKind.Damage)
                {
                    continue;
                }

                found++;
                Assert.AreEqual(MathF.Abs(degreesBeside) < 30f ? ThreatArrowKind.AimingInView : ThreatArrowKind.Aiming, arrow.Kind);
                Assert.That(MathF.Max(MathF.Abs(arrow.Arrow.Position.X), MathF.Abs(arrow.Arrow.Position.Y)), Is.EqualTo(0.9f).Within(1e-3f), "au bord de l'écran");
                if (MathF.Abs(degreesBeside) >= 30f && MathF.Abs(degreesBeside) <= 120f)
                {
                    Assert.AreEqual(MathF.Sign(degreesBeside), MathF.Sign(arrow.Arrow.Direction.X), "du côté du robot");
                }
            }

            Assert.AreEqual(1, found, "exactement un indicateur rouge pour le robot " + robotId);
        }
    }
}
