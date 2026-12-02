using System;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class HudModelTests
    {
        private static FakeWorldGeometry OpenRoom()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f);
            room.PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f);
            return room;
        }

        [Test]
        public void Scan_progress_follows_the_floor_area_and_the_duration_and_the_hint_comes_after_15_s()
        {
            var rig = new SimRig(OpenRoom());
            rig.Geometry.DetectedFloorArea = 1f;
            Assert.AreEqual(HudScreen.Scan, rig.Hud.Screen);
            Assert.AreEqual(0f, rig.Hud.ScanTimeFraction);

            rig.StepUntil(() => false, 1.5);
            Assert.AreEqual(0.25f, rig.Hud.ScanAreaFraction, 1e-4f);
            Assert.AreEqual(0.5f, rig.Hud.ScanTimeFraction, 1e-3f);
            Assert.IsFalse(rig.Hud.ScanHint);

            rig.StepUntil(() => false, 13.4);
            Assert.AreEqual(1f, rig.Hud.ScanTimeFraction);
            Assert.IsFalse(rig.Hud.ScanHint, "14,9 s : pas encore de conseil");
            rig.StepUntil(() => false, 0.2);
            Assert.IsTrue(rig.Hud.ScanHint);
            Assert.AreEqual(HudScreen.Scan, rig.Hud.Screen);

            rig.Geometry.DetectedFloorArea = 9f;
            rig.Step();
            Assert.AreEqual(HudScreen.Combat, rig.Hud.Screen);
            Assert.IsFalse(rig.Hud.ScanHint);
            Assert.AreEqual(1f, rig.Hud.ScanAreaFraction);
        }

        [Test]
        public void Combat_shows_health_cover_weapon_and_the_unlimited_pistol_reserve()
        {
            var rig = new SimRig(OpenRoom());
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 5));
            HudModel hud = rig.Hud;
            Assert.AreEqual(HudScreen.Combat, hud.Screen);
            Assert.AreEqual((100, 100, 1f), (hud.Health, hud.MaxHealth, hud.HealthFraction));
            Assert.IsFalse(hud.InCover, "pièce nue : les robots voient le joueur");
            Assert.AreEqual(TextKey.WeaponPistol, hud.WeaponKey);
            Assert.AreEqual((12, true), (hud.Magazine, hud.ReserveUnlimited));
            Assert.AreEqual("12 / ∞", hud.AmmoText(new TextTable(Language.French)));
            Assert.IsFalse(hud.ScoreUnrecorded);
            Assert.IsNull(hud.PauseReasonKey);

            // Un tir vide une balle ; le rechargement se voit tant qu'il dure.
            rig.Step(new PlayerInput(triggerHeld: true, triggerPressed: true));
            Assert.AreEqual(11, hud.Magazine);
            rig.Step(new PlayerInput(reload: true));
            Assert.IsTrue(hud.IsReloading);
            Assert.IsTrue(rig.StepUntil(() => !hud.IsReloading, 2));
            Assert.AreEqual(12, hud.Magazine);

            // La vie baisse sous les tirs, et la barre suit la vie exacte.
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Health < 100, 30));
            Assert.AreEqual(rig.Sim.Health, hud.Health);
            Assert.AreEqual(rig.Sim.HealthExact / 100f, hud.HealthFraction, 1e-6f);
        }

        [Test]
        public void The_reticle_opens_with_the_spread_and_never_closes_below_its_minimum()
        {
            // Niveau maximal : le fusil d'assaut est débloqué, sa dispersion grandit à chaque tir.
            var rig = new SimRig(OpenRoom(), options: new GameSimulationOptions { TotalXp = 10_000_000 });
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Combat, 5));
            float pistol = MathF.Tan(MathF.PI / 180f) / MathF.Tan(MathF.PI / 6f);
            Assert.AreEqual(1f, rig.Sim.SpreadDegrees);
            Assert.AreEqual(pistol, rig.Hud.ReticleRadius, 1e-5f);

            rig.Step(new PlayerInput(switchTo: WeaponId.AssaultRifle));
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Weapon == WeaponId.AssaultRifle && !rig.Sim.IsSwitchingWeapon, 3));
            Assert.AreEqual(TextKey.WeaponAssaultRifle, rig.Hud.WeaponKey);
            Assert.IsFalse(rig.Hud.ReserveUnlimited);
            float rest = rig.Hud.ReticleRadius;
            rig.StepUntil(() => false, 1.0, new PlayerInput(triggerHeld: true, triggerPressed: true));
            Assert.Greater(rig.Sim.SpreadDegrees, 1f);
            Assert.Greater(rig.Hud.ReticleRadius, rest);
            Assert.AreEqual(MathF.Tan(rig.Sim.SpreadDegrees * MathF.PI / 180f) / MathF.Tan(MathF.PI / 6f), rig.Hud.ReticleRadius, 1e-5f);

            // Un champ plus étroit grossit le même angle ; le minimum d'affichage tient toujours.
            rig.Fov = 30f;
            rig.Step();
            Assert.AreEqual(MathF.Tan(rig.Sim.SpreadDegrees * MathF.PI / 180f) / MathF.Tan(MathF.PI / 12f), rig.Hud.ReticleRadius, 1e-5f);
            rig.Settings.ReticleMinRadius = 0.9f;
            rig.Step();
            Assert.AreEqual(0.9f, rig.Hud.ReticleRadius);
        }

        [Test]
        public void Offline_groups_show_the_score_as_unrecorded()
        {
            var rig = new SimRig(OpenRoom(), FakeBackendMode.Offline);
            Assert.IsFalse(rig.Hud.ScoreUnrecorded, "rien à dire pendant le scan");
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 5));
            Assert.IsFalse(rig.Sim.IsEncounterCredited);
            Assert.IsTrue(rig.Hud.ScoreUnrecorded);
        }

        [Test]
        public void Score_and_multiplier_are_shown_with_the_decimal_mark_of_the_language()
        {
            var rig = new SimRig(OpenRoom());
            Assert.AreEqual(1f, rig.Hud.Multiplier);
            Assert.AreEqual(0, rig.Hud.StreakScore);
            Assert.AreEqual("×1,0", rig.Hud.MultiplierText(new TextTable(Language.French)));
            Assert.AreEqual("×1.0", rig.Hud.MultiplierText(new TextTable(Language.English)));
        }
    }
}
