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
    public sealed class ThreatIndicatorsTests
    {
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);

        private static SimRig SoldierInOpenRoom(ThreatIndicators arrows)
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f);
            room.PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f);
            var rig = new SimRig(room);
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            rig.AfterStep = events => arrows.Update(rig.Sim.Robots, events, rig.Pose.Position, rig.Pose.Rotation, Portrait, (float)GameSimulation.StepSeconds);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 5));
            return rig;
        }

        /// <summary>Oriente la caméra à l'horizontale, <paramref name="degrees"/> à gauche du robot
        /// (le robot se retrouve donc à droite de l'écran pour un angle positif).</summary>
        private static void LookBeside(SimRig rig, Robot robot, float degrees)
        {
            Vector3 eye = rig.Pose.Position;
            Vector3 to = robot.Position - eye;
            float yaw = MathF.Atan2(to.X, to.Z) - (degrees * MathF.PI / 180f);
            rig.Pose.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f);
        }

        [Test]
        public void A_red_arrow_points_to_an_aiming_robot_out_of_frame_and_disappears_once_it_is_in_frame()
        {
            var arrows = new ThreatIndicators(new PresentationSettings());
            SimRig rig = SoldierInOpenRoom(arrows);
            Robot soldier = rig.Robot(1);
            LookBeside(rig, soldier, 90f);
            Assert.IsTrue(rig.StepUntil(() => soldier.State == RobotState.Aiming, 20));

            ThreatArrow red = Single(arrows.Arrows, ThreatArrowKind.Aiming);
            Assert.AreEqual(1u, red.RobotId);
            Assert.Greater(red.Arrow.Direction.X, 0.9f, "robot à droite : flèche vers la droite");
            Assert.AreEqual(0.9f, red.Arrow.Position.X, 1e-4f);
            Assert.AreEqual(soldier.AimProgress, red.Strength, 1e-6f);

            // Robot derrière, à gauche : la flèche change de côté.
            LookBeside(rig, soldier, -150f);
            arrows.Update(rig.Sim.Robots, null, rig.Pose.Position, rig.Pose.Rotation, Portrait, 0f);
            Assert.Less(Single(arrows.Arrows, ThreatArrowKind.Aiming).Arrow.Direction.X, -0.9f);

            // Dans le cadre : pas de flèche, le laser se voit.
            rig.Pose.LookAt(RobotBody.CenterOf(soldier.Config, soldier.Position));
            arrows.Update(rig.Sim.Robots, null, rig.Pose.Position, rig.Pose.Rotation, Portrait, 0f);
            Assert.AreEqual(0, Count(arrows.Arrows, ThreatArrowKind.Aiming));
        }

        [Test]
        public void A_white_arrow_shows_where_damage_came_from_fades_and_disappears_after_its_duration()
        {
            var settings = new PresentationSettings { DamageArrowSeconds = 1.5f };
            var arrows = new ThreatIndicators(settings);
            SimRig rig = SoldierInOpenRoom(arrows);
            Robot soldier = rig.Robot(1);
            LookBeside(rig, soldier, -100f);
            int damaged = 0;
            GameEvent hit = default;
            Action<IReadOnlyList<GameEvent>> track = rig.AfterStep;
            rig.AfterStep = events =>
            {
                track(events);
                foreach (GameEvent e in events)
                {
                    if (e.Kind == GameEventKind.PlayerDamaged)
                    {
                        damaged++;
                        hit = e;
                    }
                }
            };
            Assert.IsTrue(rig.StepUntil(() => damaged > 0, 30));

            ThreatArrow white = Single(arrows.Arrows, ThreatArrowKind.Damage);
            Assert.AreEqual(hit.Id, white.RobotId);
            Assert.Less(white.Arrow.Direction.X, -0.9f, "tireur à gauche, hors champ");
            Assert.AreEqual(1f, white.Strength, 1e-6f);

            // Le joueur se tourne : la flèche suit le tireur.
            LookBeside(rig, soldier, 100f);
            arrows.Update(Array.Empty<Robot>(), null, rig.Pose.Position, rig.Pose.Rotation, Portrait, 0.75f);
            white = Single(arrows.Arrows, ThreatArrowKind.Damage);
            Assert.Greater(white.Arrow.Direction.X, 0.9f);
            Assert.AreEqual(0.5f, white.Strength, 1e-5f);

            arrows.Update(Array.Empty<Robot>(), null, rig.Pose.Position, rig.Pose.Rotation, Portrait, 0.76f);
            Assert.AreEqual(0, arrows.Arrows.Count);
        }

        [Test]
        public void Repeated_hits_from_the_same_robot_relight_one_arrow_instead_of_stacking()
        {
            var arrows = new ThreatIndicators(new PresentationSettings());
            SimRig rig = SoldierInOpenRoom(arrows);
            int damaged = 0;
            Action<IReadOnlyList<GameEvent>> track = rig.AfterStep;
            rig.AfterStep = events =>
            {
                track(events);
                foreach (GameEvent e in events)
                {
                    damaged += e.Kind == GameEventKind.PlayerDamaged ? 1 : 0;
                }
            };
            Assert.IsTrue(rig.StepUntil(() => damaged >= 2, 40));
            Assert.AreEqual(1, Count(arrows.Arrows, ThreatArrowKind.Damage));
        }

        private static int Count(IReadOnlyList<ThreatArrow> list, ThreatArrowKind kind)
        {
            int count = 0;
            foreach (ThreatArrow arrow in list)
            {
                count += arrow.Kind == kind ? 1 : 0;
            }

            return count;
        }

        private static ThreatArrow Single(IReadOnlyList<ThreatArrow> list, ThreatArrowKind kind)
        {
            Assert.AreEqual(1, Count(list, kind), $"une seule flèche {kind}");
            foreach (ThreatArrow arrow in list)
            {
                if (arrow.Kind == kind)
                {
                    return arrow;
                }
            }

            throw new InvalidOperationException();
        }
    }
}
