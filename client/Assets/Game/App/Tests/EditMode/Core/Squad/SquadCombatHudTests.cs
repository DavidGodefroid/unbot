using System;
using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Presentation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Le HUD de combat en escouade (annexe C) lu sur la session, et non sur la simulation solo figée :
    /// sélecteur d'armes, munitions, changement d'arme et rechargement de l'arsenal local, qui ne déclare
    /// au serveur que ce que son propre arsenal a tiré ; groupe, entracte et robots restants d'après
    /// <c>WaveState</c> et les kills ; armes prêtées retirées à la mort, comme sur le serveur.
    /// </summary>
    public sealed class SquadCombatHudTests
    {
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);
        private static readonly Vector3 Eye = new Vector3(-0.5f, SquadYard.StandingEye, -3.2f);

        [Test]
        public void The_weapon_bar_follows_the_squad_arsenal_through_a_switch()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)), level: 3);
            var (combat, _) = Hud(rig);
            rig.Step(Standing());
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(WeaponId.Pistol, combat.Equipped);
            Assert.AreEqual((WeaponAccess.Unlocked, 12, -1), Slot(combat, 0), "pistolet : réserve illimitée");
            Assert.AreEqual((WeaponAccess.Unlocked, 30, 0), Slot(combat, 1), "niveau 3 : fusil d'assaut, réserve vide");
            Assert.AreEqual(WeaponAccess.Locked, combat.Weapons[2].Access);

            rig.Step(Standing(), new WeaponInput(switchTo: WeaponId.AssaultRifle));
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(WeaponId.AssaultRifle, combat.Equipped);
            Assert.IsTrue(combat.IsSwitching);
            Assert.AreEqual(WeaponId.AssaultRifle, rig.Match.SentOf<PlayerStateMessage>().Last().Weapon, "le serveur suit l'arme en main");
            for (int i = 0; i < 20; i++)
            {
                rig.Step(Standing());
            }

            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.IsFalse(combat.IsSwitching);
        }

        [Test]
        public void Every_shot_spends_the_magazine_but_only_hits_are_claimed_and_an_empty_magazine_claims_nothing()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            var (combat, hud) = Hud(rig);
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.InCover, 0, 0f));
            Vector3 center = RobotBody.CenterOf(SessionRig.Balance.Robots[RobotType.Soldier], new Vector3(0, 0, 2));
            Pose atRobot = Aim(Eye, center);
            Pose atSky = Aim(Eye, Eye + new Vector3(0, 10f, 1f));
            int fired = 0;
            int hits = 0;
            for (int i = 0; i < 12 * 10; i++)
            {
                bool press = i % 10 == 0; // 3 tirs/s : un appui toutes les 10 images
                rig.Step(i % 20 == 0 ? atRobot : atSky, new WeaponInput(press, press));
                fired += rig.Session.LastShot.HasValue ? 1 : 0;
                hits += rig.Session.LastShot?.Kind == ShotHitKind.Robot ? 1 : 0;
            }

            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(12, fired);
            Assert.AreEqual(6, hits);
            Assert.AreEqual(hits, rig.Match.SentOf<ShotClaimMessage>().Count, "un tir manqué ne part pas, mais vide le chargeur");
            Assert.AreEqual(0, combat.Weapons[0].Magazine);
            Assert.IsTrue(hud.IsReloading, "chargeur vide : rechargement");

            rig.Step(atRobot, new WeaponInput(true, true));
            Assert.IsNull(rig.Session.LastShot);
            Assert.AreEqual(hits, rig.Match.SentOf<ShotClaimMessage>().Count, "pendant le rechargement, aucune déclaration");
            for (int i = 0; i < 36; i++)
            {
                rig.Step(atRobot);
            }

            rig.Step(atRobot, new WeaponInput(true, true));
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(hits + 1, rig.Match.SentOf<ShotClaimMessage>().Count, "rechargé après 1,2 s");
            Assert.AreEqual(11, combat.Weapons[0].Magazine);
        }

        [Test]
        public void Wave_intermission_and_robots_left_come_from_the_server()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            var (combat, _) = Hud(rig);
            rig.Step(Standing());
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual((1, 2, 0), (combat.Wave, combat.RobotsLeft, combat.NextWaveSeconds));

            rig.Arrive(new ServerFrameMessage { Kills = new[] { new KillConfirmedMessage { RobotId = 2, BySeat = 1 } } });
            rig.Step(Standing());
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(1, combat.RobotsLeft);

            rig.Arrive(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Intermission, NextWaveInMs = 20000 });
            rig.Step(Standing());
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual((20, 0), (combat.NextWaveSeconds, combat.RobotsLeft));
            for (int i = 0; i < 31; i++)
            {
                rig.Step(Standing());
            }

            Assert.AreEqual(19, combat.NextWaveSeconds, "décompté localement entre deux WaveState");
            rig.Arrive(new WaveStateMessage { Wave = 2, Phase = MatchPhase.Scanning });
            rig.Step(Standing());
            Assert.AreEqual((2, 0), (combat.Wave, combat.NextWaveSeconds));
        }

        [Test]
        public void Loaned_weapons_are_lost_at_death_as_on_the_server()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            var (combat, _) = Hud(rig);
            Assert.IsTrue(rig.Session.Arsenal.LoanWeapon(WeaponId.SniperRifle, 10));
            rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 2, RemainingMs = 45000 } } });
            rig.Step(Standing());
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(WeaponAccess.Loaned, combat.Weapons[2].Access, "à terre, l'arme prêtée reste");

            rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 2 } } });
            rig.Step(Standing());
            combat.Update(Eye, Quaternion.Identity, Portrait);
            Assert.AreEqual(PlayerStatus.Recovering, rig.Session.OwnStatus);
            Assert.AreEqual(WeaponAccess.Locked, combat.Weapons[2].Access, "mort sans relève : prêt perdu");

            Assert.IsTrue(rig.Session.Arsenal.LoanWeapon(WeaponId.SniperRifle, 10));
            rig.Step(Standing());
            Assert.IsTrue(rig.Session.Arsenal.IsLoaned(WeaponId.SniperRifle), "toujours en récupération : pas de seconde mort");
        }

        /// <summary>Octets alloués par 200 images, après 300 d'échauffement, moins ceux d'un témoin sans travail
        /// (le compteur alloue lui-même à ses premiers appels, et la compilation à plusieurs niveaux aussi).</summary>
        internal static long AllocatedBy(Action frame)
        {
            long Measure(Action work)
            {
                for (int i = 0; i < 300; i++)
                {
                    work();
                }

                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 200; i++)
                {
                    work();
                }

                return GC.GetAllocatedBytesForCurrentThread() - start;
            }

            long control = Measure(() => { });
            return Measure(frame) - control;
        }

        internal static (CombatHud Combat, SquadHudSource Hud) Hud(Rig rig)
        {
            var hud = new SquadHudSource(SessionRig.Balance, rig.Session);
            return (new CombatHud(SessionRig.Balance, new PresentationSettings(), hud), hud);
        }

        private static (WeaponAccess, int, int) Slot(CombatHud combat, int i) => (combat.Weapons[i].Access, combat.Weapons[i].Magazine, combat.Weapons[i].Reserve);
    }
}
