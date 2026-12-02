using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotViewModelTests
    {
        private static RobotConfig Soldier => SimRig.Balance.Robots[RobotType.Soldier];

        [Test]
        public void At_60_Hz_the_display_moves_continuously_one_step_behind_without_overshoot()
        {
            var model = new RobotViewModel(SimRig.Balance.Robots);
            var random = new Random(3);
            const float speed = 1.2f;
            int step = 0;
            double time = 0;
            float last = float.NegativeInfinity;
            model.Capture(null, Vector3.Zero);
            Sample(model, 0f);
            for (int frame = 0; frame < 400; frame++)
            {
                double delta = 0.012 + (random.NextDouble() * 0.01);
                time += delta;
                // Pas de 1/30 s dus à cet instant ; alpha : reste de l'accumulateur.
                int due = (int)Math.Floor((time / GameSimulation.StepSeconds) + 1e-9);
                while (step < due)
                {
                    step++;
                    Sample(model, (float)(step * GameSimulation.StepSeconds * speed));
                }

                float alpha = (float)((time / GameSimulation.StepSeconds) - due);
                RobotDisplay robot = model.Robots[0];
                float x = robot.DisplayPosition(alpha).X;
                Assert.GreaterOrEqual(x, last - 1e-5f, "jamais en arrière");
                Assert.LessOrEqual(x, robot.Position.X + 1e-5f, "jamais au-delà du dernier pas");
                Assert.GreaterOrEqual(x, robot.PreviousPosition.X - 1e-5f);
                if (frame > 0)
                {
                    Assert.LessOrEqual(x - last, (speed * delta) + 1e-4f, "pas de saut");
                }

                // Mouvement uniforme : l'affichage montre la position d'un pas plus tôt.
                Assert.AreEqual((float)(Math.Max(0.0, time - GameSimulation.StepSeconds) * speed), x, 2e-3f);
                last = x;
            }
        }

        [Test]
        public void The_yaw_turns_the_short_way_and_alpha_is_clamped()
        {
            Assert.AreEqual(MathF.PI, RobotViewModel.LerpAngle(3f, -3f, 0.5f) % (2f * MathF.PI), 1e-4f);
            Assert.AreEqual(-3f + (2f * MathF.PI), RobotViewModel.LerpAngle(3f, -3f, 1f), 1e-4f);
            // Écart supérieur à π dans l'autre sens : on retranche un tour.
            Assert.AreEqual(-MathF.PI, RobotViewModel.LerpAngle(-3f, 3f, 0.5f), 1e-4f);
            Assert.AreEqual(4f - (2f * MathF.PI), RobotViewModel.LerpAngle(0f, 4f, 1f), 1e-4f);
            Assert.AreEqual(1f, RobotViewModel.LerpAngle(0f, 1f, 2f));
            Assert.AreEqual(0f, RobotViewModel.LerpAngle(0f, 1f, float.NaN));
        }

        [Test]
        public void A_new_robot_appears_in_place_and_a_robot_gone_from_the_simulation_is_removed()
        {
            var model = new RobotViewModel(SimRig.Balance.Robots);
            model.BeginCapture();
            model.Track(new RobotSample(4, Soldier, RobotState.Destroyed, new Vector3(1f, 0f, 2f), 0f, 0f, SimRig.Balance.Robots.DestroyedDurationSeconds / 2f), Vector3.Zero);
            model.EndCapture();
            RobotDisplay robot = model.Robots[0];
            Assert.AreEqual(robot.Position, robot.DisplayPosition(0f), "pas de glissement depuis l'origine");
            Assert.AreEqual((RobotAnimation.Destroyed, 0.5f), (robot.Animation, robot.Progress));
            Assert.IsFalse(robot.LaserVisible);

            model.Capture(Array.Empty<Robot>(), Vector3.Zero);
            Assert.AreEqual(0, model.Robots.Count);
        }

        [Test]
        public void A_soldier_drops_in_then_aims_its_laser_from_the_muzzle_at_the_camera()
        {
            var rig = new SimRig(new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) });
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            var model = new RobotViewModel(rig.Config.Robots);
            rig.AfterStep = _ => model.Capture(rig.Sim.Robots, rig.Pose.Position);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Robots.Count > 0, 5));

            RobotDisplay display = model.Robots[0];
            Robot soldier = rig.Robot(display.Id);
            Assert.AreEqual(RobotType.Soldier, display.Type);
            Assert.AreEqual(RobotAnimation.Arriving, display.Animation);
            Assert.AreEqual(0f, display.BaseOffset, "robot au sol : la position est le pied");
            float arrival = display.Progress;
            rig.Step();
            Assert.Greater(display.Progress, arrival);

            Assert.IsTrue(rig.StepUntil(() => soldier.State == RobotState.Aiming && soldier.AimProgress > 0.3f, 20));
            Assert.AreEqual(RobotAnimation.Aiming, display.Animation);
            Assert.IsTrue(display.LaserVisible);
            Assert.AreEqual(soldier.AimProgress, display.Progress, 1e-6f);
            Assert.AreEqual(soldier.Position, display.Position);
            Assert.AreEqual(soldier.Muzzle, display.LaserStart(1f));
            Assert.AreEqual(rig.Pose.Position, display.LaserEnd);
        }

        private static void Sample(RobotViewModel model, float x)
        {
            model.BeginCapture();
            model.Track(new RobotSample(1, Soldier, RobotState.Advancing, new Vector3(x, 0f, 0f), 0f, 0f, 0f), Vector3.Zero);
            model.EndCapture();
        }
    }
}
