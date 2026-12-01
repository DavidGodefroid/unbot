using System;
using System.Numerics;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Scan initial (annexe A), pauses de sécurité et rappel de pause (section 7), pas fixe.</summary>
    public class ScanAndPauseTests
    {
        private static SimWorld Room() => new SimWorld(FakeWorldGeometry.LivingRoom());

        /// <summary>Monde où le scan ne finit jamais : aucun sol détecté.</summary>
        private static SimWorld Unscanned()
        {
            SimWorld world = Room();
            world.Geometry.DetectedFloorArea = 0f;
            return world;
        }

        [Fact]
        public void Spec_values_of_the_scan_and_of_the_break_reminder()
        {
            Assert.Equal(4f, SimWorld.Config.Spawn.ScanMinFloorAreaSquareMeters);
            Assert.Equal(3f, SimWorld.Config.Spawn.ScanMinDurationSeconds);
            Assert.Equal(15f, SimWorld.Config.Spawn.ScanHintAfterSeconds);
            Assert.Equal(30, SimWorld.Config.Safety.BreakReminderMinutes);
            Assert.Equal(30, GameSimulation.StepsPerSecond);
        }

        [Fact]
        public void Scan_lasts_3_seconds_even_when_the_floor_is_already_detected()
        {
            SimWorld world = Room();

            world.Step(89);
            Assert.Equal(GameState.Scanning, world.Sim.State);
            Assert.Empty(world.Log);

            world.Step();
            Assert.Equal(GameState.Combat, world.Sim.State);
            Assert.Equal(90u, Assert.Single(world.Of(GameEventKind.ScanCompleted)).Step);
        }

        [Fact]
        public void Scan_waits_for_4_square_meters_of_floor()
        {
            SimWorld world = Room();
            world.Geometry.DetectedFloorArea = 3.9f;

            world.Step(SimWorld.Steps(10));
            Assert.Equal(GameState.Scanning, world.Sim.State);
            Assert.Equal(10f, world.Sim.ScanSeconds, 3);

            world.Geometry.DetectedFloorArea = 4f;
            world.Step();
            Assert.Equal(GameState.Combat, world.Sim.State);
        }

        [Fact]
        public void Scan_gives_one_hint_after_15_seconds_and_goes_on()
        {
            SimWorld world = Unscanned();

            world.Step(449);
            Assert.Empty(world.Log);

            world.Step(SimWorld.Steps(25));
            Assert.Equal(450u, Assert.Single(world.Log).Step);
            Assert.Equal(GameEventKind.ScanHint, world.Log[0].Kind);
            Assert.Equal(GameState.Scanning, world.Sim.State);

            world.Geometry.DetectedFloorArea = 21f;
            world.Step();
            Assert.Equal(GameState.Combat, world.Sim.State);
        }

        [Fact]
        public void More_than_15_kmh_for_3_seconds_pauses_and_2_9_seconds_does_not()
        {
            SimWorld world = Unscanned();
            world.Pose.Velocity = new Vector3(0f, 0f, 16f / 3.6f);

            world.Step(87);
            Assert.Equal(GameState.Scanning, world.Sim.State);
            Assert.Equal(PauseReason.None, world.Sim.PauseReason);

            world.Step(3);
            Assert.Equal(GameState.Paused, world.Sim.State);
            Assert.Equal(GameState.Scanning, world.Sim.Phase);
            Assert.Equal(PauseReason.Speed, world.Sim.PauseReason);
            GameEvent paused = Assert.Single(world.Log);
            Assert.Equal(GameEventKind.Paused, paused.Kind);
            Assert.Equal((int)PauseReason.Speed, paused.Detail);
            Assert.Equal(90u, paused.Step);
        }

        [Theory]
        [InlineData(false, true, PauseReason.TrackingLost)]
        [InlineData(true, false, PauseReason.LowLight)]
        public void Lost_tracking_or_low_light_pauses_at_once_and_only_the_player_resumes(bool tracking, bool light, PauseReason reason)
        {
            SimWorld world = Unscanned();
            world.Step(30);
            world.Pose.IsTracking = tracking;
            world.Pose.IsLightSufficient = light;

            world.Step();
            Assert.Equal(GameState.Paused, world.Sim.State);
            Assert.Equal(reason, world.Sim.PauseReason);

            // Le suivi et la lumière reviennent : la pause dure tant que le joueur ne reprend pas.
            world.Pose.IsTracking = true;
            world.Pose.IsLightSufficient = true;
            world.Step(SimWorld.Steps(20));
            Assert.Equal(GameState.Paused, world.Sim.State);

            world.Step(new PlayerInput(resume: true));
            Assert.Equal(GameState.Scanning, world.Sim.State);
            Assert.Equal(GameEventKind.Resumed, world.Log[^1].Kind);
            Assert.Equal(2, world.Log.Count);
        }

        [Fact]
        public void Resume_is_ignored_while_tracking_is_still_lost()
        {
            SimWorld world = Unscanned();
            world.Pose.IsTracking = false;

            world.Step(10, new PlayerInput(resume: true));

            Assert.Equal(GameState.Paused, world.Sim.State);
            Assert.Single(world.Log);
        }

        [Fact]
        public void Nothing_advances_during_a_pause()
        {
            SimWorld world = Unscanned();
            world.Step(100);
            world.Pose.IsTracking = false;
            world.Step(200);
            world.Pose.IsTracking = true;
            world.Step(new PlayerInput(resume: true));

            // 100 pas joués, 201 en pause ou à reprendre : ni le temps de jeu ni le scan n'ont avancé.
            Assert.Equal(301u, world.Sim.StepCount);
            Assert.Equal(100 / 30.0, world.Sim.PlaySeconds, 9);
            Assert.Equal(100 / 30f, world.Sim.ScanSeconds, 3);

            world.Step(349);
            Assert.Equal(0, world.Count(GameEventKind.ScanHint));
            world.Step();
            Assert.Equal(1, world.Count(GameEventKind.ScanHint));
        }

        [Fact]
        public void Break_reminder_comes_after_every_30_minutes_of_play_pauses_excluded()
        {
            SimWorld world = Unscanned();
            world.Step(1000);
            world.Pose.IsLightSufficient = false;
            world.Step(500);
            world.Pose.IsLightSufficient = true;
            world.Step(new PlayerInput(resume: true));
            world.Step(SimWorld.Steps(3600));

            var reminders = world.Of(GameEventKind.BreakReminder);
            Assert.Equal(2, reminders.Count);
            Assert.Equal(54000u + 501u, reminders[0].Step);
            Assert.Equal(30, reminders[0].Amount);
            Assert.Equal(108000u + 501u, reminders[1].Step);
            Assert.Equal(60, reminders[1].Amount);
        }

        [Fact]
        public void Advance_runs_one_step_per_thirtieth_of_a_second_of_real_time()
        {
            SimWorld world = Unscanned();
            GameSimulation sim = world.Sim;

            Assert.Equal(0, sim.Advance(0.016, default));
            Assert.Equal(0, sim.Advance(0.016, default));
            Assert.Equal(1, sim.Advance(0.016, default));
            Assert.Equal(1, sim.Advance(1.0 / 30.0, default));
            Assert.Equal(2, sim.Advance(0.070, default));
            Assert.Equal(0, sim.Advance(0.0, default));
            Assert.Equal(4u, sim.StepCount);

            int steps = 0;
            for (int i = 0; i < 600; i++)
            {
                steps += sim.Advance(1.0 / 60.0, default);
            }

            Assert.Equal(300, steps);
        }

        [Fact]
        public void Advance_catches_up_5_steps_at_most_and_drops_the_rest()
        {
            SimWorld world = Unscanned();

            Assert.Equal(5, world.Sim.Advance(2.0, default));
            Assert.Equal(0, world.Sim.Advance(0.01, default));
            Assert.Equal(1, world.Sim.Advance(0.03, default));
        }

        [Fact]
        public void Advance_keeps_a_press_until_a_step_can_use_it()
        {
            SimWorld world = Unscanned();
            world.Pose.IsTracking = false;
            world.Sim.Advance(0.04, default);
            world.Pose.IsTracking = true;

            Assert.Equal(0, world.Sim.Advance(0.01, new PlayerInput(resume: true)));
            Assert.Equal(GameState.Paused, world.Sim.State);

            Assert.Equal(1, world.Sim.Advance(0.03, default));
            Assert.Equal(GameState.Scanning, world.Sim.State);
        }

        [Theory]
        [InlineData(-0.001)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void Advance_refuses_a_duration_that_is_not_finite_and_positive(double delta)
        {
            SimWorld world = Unscanned();

            Assert.Throws<ArgumentOutOfRangeException>(() => world.Sim.Advance(delta, default));
        }

        [Fact]
        public void Constructor_refuses_missing_parts_and_a_cap_below_one_step()
        {
            SimWorld world = Room();
            var random = new SeededRandom(1);

            Assert.Throws<ArgumentNullException>(() => new GameSimulation(null!, world.Geometry, world.Pose, random, world.Backend));
            Assert.Throws<ArgumentNullException>(() => new GameSimulation(SimWorld.Config, null!, world.Pose, random, world.Backend));
            Assert.Throws<ArgumentNullException>(() => new GameSimulation(SimWorld.Config, world.Geometry, null!, random, world.Backend));
            Assert.Throws<ArgumentNullException>(() => new GameSimulation(SimWorld.Config, world.Geometry, world.Pose, null!, world.Backend));
            Assert.Throws<ArgumentNullException>(() => new GameSimulation(SimWorld.Config, world.Geometry, world.Pose, random, null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GameSimulation(
                SimWorld.Config, world.Geometry, world.Pose, random, world.Backend, new GameSimulationOptions { MaxStepsPerAdvance = 0 }));
        }

        [Fact]
        public void A_new_game_starts_alive_at_full_health_with_no_streak()
        {
            GameSimulation sim = Room().Sim;

            // Section 2 : 100 points de vie, multiplicateur de série à ×1.
            Assert.Equal(100, sim.Health);
            Assert.Equal(100f, sim.HealthExact);
            Assert.Equal(100, sim.MaxHealth);
            Assert.Equal(0f, sim.RecoverySecondsRemaining);
            Assert.Equal(0, sim.StreakScore);
            Assert.Equal(0, sim.StreakKills);
            Assert.Equal(1f, sim.Multiplier);
            Assert.Equal(0, sim.BestStreakScore);
            Assert.Equal(0, sim.LastStreakScore);
            Assert.Equal(0, sim.DroppedEventCount);
        }
    }
}
