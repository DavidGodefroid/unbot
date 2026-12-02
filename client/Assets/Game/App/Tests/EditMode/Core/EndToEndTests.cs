using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Critère M2 côté logique (section 10) : scan, un Soldat, règle de couverture, tir du
    /// joueur, HUD — la vraie session, à 60 images/s, dans le salon de test.</summary>
    public sealed class EndToEndTests
    {
        [Test]
        public void The_scan_ends_once_4_m2_are_detected_and_3_s_have_passed()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            rig.Geometry.DetectedFloorArea = 3.9f;
            rig.TickUntil(() => false, 5);
            Assert.AreEqual(HudScreen.Scan, rig.Session.Hud.Screen);
            Assert.AreEqual(1f, rig.Session.Hud.ScanTimeFraction);
            Assert.AreEqual(3.9f / 4f, rig.Session.Hud.ScanAreaFraction, 1e-5f);
            rig.Geometry.DetectedFloorArea = 4f;
            rig.Tick();
            rig.Tick();
            Assert.AreEqual(HudScreen.Combat, rig.Session.Hud.Screen);

            var fresh = new SessionRig(FakeWorldGeometry.LivingRoom());
            fresh.Geometry.DetectedFloorArea = 4f;
            Assert.IsTrue(fresh.TickUntil(() => fresh.Count(GameEventKind.ScanCompleted) == 1, 5));
            Assert.AreEqual(90u, fresh.Log.Find(e => e.Kind == GameEventKind.ScanCompleted).Step, "3 s à 30 pas par seconde");
        }

        [Test]
        public void Offline_the_hud_says_the_score_is_not_recorded()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom(), FakeBackendMode.Offline);
            rig.Geometry.DetectedFloorArea = 20f;
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 5));
            Assert.IsTrue(rig.Session.Hud.ScoreUnrecorded);
            Assert.AreEqual("Hors connexion : score non enregistré", new TextTable(Language.French).Get(TextKey.HudUnrecorded));
        }
    }
}
