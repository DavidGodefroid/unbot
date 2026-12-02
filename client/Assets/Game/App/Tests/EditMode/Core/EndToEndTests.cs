using System;
using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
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
        public void One_soldier_is_shown_cover_blocks_its_shots_and_the_player_destroys_it_in_the_open()
        {
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom());
            rig.Geometry.DetectedFloorArea = 20f;
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            GameSession session = rig.Session;

            // (b) Le Soldat apparaît ; son modèle d'affichage existe et suit sa position.
            Assert.IsTrue(rig.TickUntil(() => rig.Sim.Robots.Count == 1, 5));
            Robot soldier = rig.Sim.Robots[0];
            Assert.AreEqual(RobotType.Soldier, soldier.Type);
            RobotDisplay display = session.Robots.Robots[0];
            Assert.AreEqual((soldier.Id, RobotAnimation.Arriving), (display.Id, display.Animation));
            Assert.IsTrue(rig.TickUntil(() => soldier.State == RobotState.Aiming && soldier.AimProgress >= 0.6f, 20));
            Assert.AreEqual(soldier.Position, display.Position);
            Assert.IsTrue(display.LaserVisible);

            // (c) Derrière la bibliothèque : le tir est bloqué, « à couvert », la vie ne baisse pas.
            int hidden = rig.Log.Count;
            int health = rig.Sim.Health;
            rig.BeforeFrame = () =>
            {
                if (rig.Geometry.IsLineClear(soldier.Muzzle, rig.Pose.Position))
                {
                    Assert.IsTrue(rig.MoveTo(spot => !rig.Geometry.IsLineClear(soldier.Muzzle, spot), soldier.Position));
                }
            };
            Assert.IsTrue(rig.TickUntil(() => rig.Count(GameEventKind.RobotShot, hidden) >= 1, 5));
            rig.TickUntil(() => false, 2);
            for (int i = hidden; i < rig.Log.Count; i++)
            {
                Assert.IsFalse(rig.Log[i].Kind == GameEventKind.RobotShot && rig.Log[i].Detail != (int)RobotShotOutcome.Blocked, "tir non bloqué");
            }

            Assert.AreEqual(0, rig.Count(GameEventKind.PlayerDamaged, hidden));
            Assert.AreEqual(health, rig.Sim.Health);
            Assert.IsTrue(session.Hud.InCover);

            // (d) Tir du joueur à travers la bibliothèque : le robot n'est pas touché.
            Vector3 Center() => RobotBody.CenterOf(soldier.Config, soldier.Position);
            Assert.IsTrue(rig.MoveTo(spot => !rig.Geometry.IsLineClear(spot, Center()) && !rig.Geometry.IsLineClear(soldier.Muzzle, spot), soldier.Position));
            rig.BeforeFrame = () => rig.Pose.LookAt(Center());
            int throughShelf = rig.Log.Count;
            int robotHealth = soldier.Health;
            rig.Tick(new RawInput(fireDown: true, firePressedThisFrame: true));
            Assert.IsTrue(rig.TickUntil(() => rig.Count(GameEventKind.PlayerShot, throughShelf) == 1, 0.2));
            Assert.AreEqual((int)ShotHitKind.World, rig.Log.FindLast(e => e.Kind == GameEventKind.PlayerShot).Detail, "bloqué par le décor");
            Assert.AreEqual(0, rig.Count(GameEventKind.RobotHit, throughShelf));
            Assert.AreEqual(robotHealth, soldier.Health);

            // (c) À découvert, le Soldat sur la gauche hors champ : la vie baisse, flèche blanche à gauche.
            int exposed = rig.Log.Count;
            rig.BeforeFrame = () =>
            {
                if (!rig.Geometry.IsLineClear(soldier.Muzzle, rig.Pose.Position))
                {
                    Assert.IsTrue(rig.MoveTo(spot => rig.Geometry.IsLineClear(soldier.Muzzle, spot), soldier.Position));
                }

                Vector3 to = soldier.Position - rig.Pose.Position;
                rig.Pose.Rotation = Quaternion.CreateFromYawPitchRoll(MathF.Atan2(to.X, to.Z) + (MathF.PI / 2f), 0f, 0f);
            };
            Assert.IsTrue(rig.TickUntil(() => rig.Count(GameEventKind.PlayerDamaged, exposed) >= 1, 20));
            Assert.Less(rig.Sim.Health, health);
            Assert.AreEqual(rig.Sim.Health, session.Hud.Health);
            Assert.IsFalse(session.Hud.InCover);
            ThreatArrow white = Array.Find(ToArray(session.Threats), a => a.Kind == ThreatArrowKind.Damage);
            Assert.AreEqual(soldier.Id, white.RobotId);
            Assert.Less(white.Arrow.Direction.X, -0.9f, "tireur à gauche de la caméra");

            // (d) À découvert : touché puis détruit, score affiché.
            int frames = 0;
            rig.BeforeFrame = () =>
            {
                Vector3 weak = RobotBody.WeakPointOf(soldier.Config, soldier.Position);
                if (!rig.Geometry.IsLineClear(rig.Pose.Position, weak))
                {
                    Assert.IsTrue(rig.MoveTo(spot => rig.Geometry.IsLineClear(spot, weak), soldier.Position));
                }

                rig.Pose.LookAt(weak);
            };
            int firing = rig.Log.Count;
            for (int i = 0; i < 60 * 30 && rig.Count(GameEventKind.RobotDestroyed) == 0; i++)
            {
                frames++;
                bool press = i % 4 == 0;
                rig.Tick(new RawInput(fireDown: press, firePressedThisFrame: press));
            }

            Assert.AreEqual(1, rig.Count(GameEventKind.RobotDestroyed), $"{frames} images");
            Assert.Greater(rig.Count(GameEventKind.RobotHit, firing), 0);
            GameEvent lastHit = rig.Log.FindLast(e => e.Kind == GameEventKind.RobotHit);
            RobotDisplay shown = session.Robots.Robots[0];
            Assert.AreEqual(rig.Log.Count(e => e.Kind == GameEventKind.RobotHit && e.Id == soldier.Id), shown.HitSerial, "chaque impact est remis à l'affichage");
            Assert.AreEqual(lastHit.Position, shown.HitPosition);
            Assert.AreEqual(lastHit.Flag, shown.HitWeakPoint);
            Assert.AreEqual(soldier.Config.Points, session.Hud.StreakScore, "25 points, multiplicateur 1");
            Assert.IsFalse(session.Hud.ScoreUnrecorded);
            Assert.AreEqual(RobotAnimation.Destroyed, session.Robots.Robots[0].Animation);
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

        private static ThreatArrow[] ToArray(ThreatIndicators threats)
        {
            var arrows = new ThreatArrow[threats.Arrows.Count];
            for (int i = 0; i < arrows.Length; i++)
            {
                arrows[i] = threats.Arrows[i];
            }

            return arrows;
        }
    }
}
