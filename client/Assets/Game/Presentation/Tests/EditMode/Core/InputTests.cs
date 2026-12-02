using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class InputTests
    {
        [Test]
        public void The_clock_runs_the_same_steps_as_Advance_and_keeps_alpha_between_0_and_1()
        {
            var rig = new SimRig(FakeWorldGeometry.LivingRoom());
            var clock = new FixedStepClock(GameSimulation.StepSeconds, new GameSimulationOptions().MaxStepsPerAdvance);
            var random = new Random(7);
            int total = 0;
            for (int frame = 0; frame < 600; frame++)
            {
                // Images de 4 à 40 ms, et quelques à-coups de 300 ms (plus de 5 pas : le surplus est abandonné).
                double delta = frame % 97 == 0 ? 0.3 : 0.004 + (random.NextDouble() * 0.036);
                int steps = clock.Accumulate(delta);
                Assert.AreEqual(rig.Sim.Advance(delta, default), steps, $"image {frame}");
                Assert.That(clock.Alpha, Is.InRange(0f, 1f));
                total += steps;
            }

            Assert.AreEqual(total, (int)rig.Sim.StepCount);
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.Accumulate(-1));
        }

        [Test]
        public void A_held_button_gives_one_press_edge_then_only_the_held_state()
        {
            var mapper = new InputMapper();
            mapper.Frame(new RawInput(fireDown: true, firePressedThisFrame: true));
            PlayerInput first = mapper.TakeStep();
            Assert.AreEqual((true, true), (first.TriggerHeld, first.TriggerPressed));
            mapper.Frame(new RawInput(fireDown: true));
            PlayerInput second = mapper.TakeStep();
            Assert.AreEqual((true, false), (second.TriggerHeld, second.TriggerPressed));
            mapper.Frame(default);
            Assert.IsFalse(mapper.TakeStep().TriggerHeld);
        }

        [Test]
        public void Two_render_frames_in_one_step_give_one_edge_and_the_latest_held_state()
        {
            var mapper = new InputMapper();
            mapper.Frame(new RawInput(fireDown: true, reloadPressed: true, switchTo: WeaponId.AssaultRifle));
            mapper.Frame(new RawInput(fireDown: true, zoomPressed: true));
            mapper.Frame(new RawInput(fireDown: true, switchTo: WeaponId.SniperRifle));
            Assert.IsTrue(mapper.HasPendingEdges);
            PlayerInput step = mapper.TakeStep();
            Assert.IsTrue(step.TriggerPressed && step.TriggerHeld && step.Reload);
            Assert.IsFalse(step.Zoom, "changer d'arme coupe le zoom");
            Assert.AreEqual(WeaponId.SniperRifle, step.SwitchTo, "le changement le plus récent l'emporte");
            Assert.IsFalse(mapper.HasPendingEdges);
        }

        [Test]
        public void The_zoom_is_a_toggle_one_tap_on_one_tap_off_cut_by_a_weapon_change_or_a_weapon_without_zoom()
        {
            var mapper = new InputMapper();
            mapper.Frame(new RawInput(zoomPressed: true));
            Assert.IsTrue(mapper.TakeStep().Zoom, "une touche : zoom");
            for (int frame = 0; frame < 10; frame++)
            {
                mapper.Frame(default);
                Assert.IsTrue(mapper.TakeStep().Zoom, "le zoom reste sans tenir le bouton");
            }

            mapper.Frame(new RawInput(zoomPressed: true));
            Assert.IsFalse(mapper.TakeStep().Zoom, "deuxième touche : plus de zoom");

            mapper.Frame(new RawInput(zoomPressed: true));
            mapper.Frame(new RawInput(switchTo: WeaponId.Pistol));
            Assert.IsFalse(mapper.TakeStep().Zoom, "changement d'arme");

            mapper.Frame(new RawInput(zoomPressed: true));
            Assert.IsTrue(mapper.ZoomOn);
            mapper.Frame(default, zoomAvailable: false);
            Assert.IsFalse(mapper.TakeStep().Zoom, "arme sans zoom en main (prêt terminé, mort)");
            mapper.Frame(new RawInput(zoomPressed: true), zoomAvailable: false);
            Assert.IsFalse(mapper.ZoomOn, "pas de zoom sur une arme qui ne zoome pas");
        }

        [Test]
        public void Several_steps_in_one_render_frame_get_the_edges_once()
        {
            var mapper = new InputMapper();
            mapper.Frame(new RawInput(fireDown: true, resumePressed: true));
            Assert.IsTrue(mapper.TakeStep().Resume);
            PlayerInput caughtUp = mapper.TakeStep();
            Assert.IsFalse(caughtUp.TriggerPressed || caughtUp.Resume);
            Assert.IsTrue(caughtUp.TriggerHeld);
        }

        [Test]
        public void A_tap_shorter_than_a_frame_still_presses_the_trigger_once_and_is_kept_until_a_step()
        {
            var mapper = new InputMapper();
            mapper.Frame(new RawInput(firePressedThisFrame: true));
            mapper.Frame(default);
            PlayerInput step = mapper.TakeStep();
            Assert.AreEqual((false, true), (step.TriggerHeld, step.TriggerPressed));
            Assert.IsFalse(mapper.TakeStep().TriggerPressed);

            mapper.Frame(new RawInput(reloadPressed: true));
            mapper.ClearEdges();
            Assert.IsFalse(mapper.TakeStep().Reload, "fronts oubliés pendant la pause du joueur");
        }

        [Test]
        public void At_120_Hz_a_tap_in_a_frame_without_a_step_fires_one_pistol_shot()
        {
            var rig = new SimRig(new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) });
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Combat, 5));
            var clock = new FixedStepClock(GameSimulation.StepSeconds, 5);
            var mapper = new InputMapper();
            for (int frame = 0; frame < 8; frame++)
            {
                mapper.Frame(new RawInput(firePressedThisFrame: frame == 0));
                int steps = clock.Accumulate(1.0 / 120.0);
                if (frame == 0)
                {
                    Assert.AreEqual(0, steps, "image sans pas : le front attend");
                }

                for (; steps > 0; steps--)
                {
                    rig.Step(mapper.TakeStep());
                }
            }

            Assert.AreEqual(1, rig.Log.FindAll(e => e.Kind == GameEventKind.PlayerShot).Count);
            Assert.AreEqual(11, rig.Sim.Magazine);
        }
    }
}
