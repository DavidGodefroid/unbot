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

        /// <summary>Compte les dégâts reçus et garde le dernier.</summary>
        private static Func<int> TrackDamage(SimRig rig, Action<GameEvent> onHit = null)
        {
            int damaged = 0;
            Action<IReadOnlyList<GameEvent>> track = rig.AfterStep;
            rig.AfterStep = events =>
            {
                track(events);
                foreach (GameEvent e in events)
                {
                    if (e.Kind == GameEventKind.PlayerDamaged)
                    {
                        damaged++;
                        onHit?.Invoke(e);
                    }
                }
            };
            return () => damaged;
        }

        [Test]
        public void No_white_arrow_when_the_shooter_is_in_the_axis_of_the_camera_or_on_it()
        {
            var arrows = new ThreatIndicators(new PresentationSettings { DamageArrowSeconds = 100f });
            SimRig rig = SoldierInOpenRoom(arrows);
            GameEvent hit = default;
            Func<int> damaged = TrackDamage(rig, e => hit = e);
            Assert.IsTrue(rig.StepUntil(() => damaged() > 0, 30));
            Vector3 eye = rig.Pose.Position;

            // Tireur exactement derrière : aucune direction, donc aucune flèche (pas de côté arbitraire).
            rig.Pose.LookAt(eye + (eye - hit.Position));
            arrows.Update(Array.Empty<Robot>(), null, eye, rig.Pose.Rotation, Portrait, 0f);
            Assert.AreEqual(0, arrows.Arrows.Count);

            // Exactement devant, puis caméra sur le tireur : pas de flèche non plus.
            rig.Pose.LookAt(hit.Position);
            arrows.Update(Array.Empty<Robot>(), null, eye, rig.Pose.Rotation, Portrait, 0f);
            Assert.AreEqual(0, arrows.Arrows.Count);
            arrows.Update(Array.Empty<Robot>(), null, hit.Position, rig.Pose.Rotation, Portrait, 0f);
            Assert.AreEqual(0, arrows.Arrows.Count);

            // Le joueur se tourne : la flèche revient, la source n'est pas oubliée.
            LookBeside(rig, rig.Robot(1), 90f);
            arrows.Update(Array.Empty<Robot>(), null, eye, rig.Pose.Rotation, Portrait, 0f);
            Assert.AreEqual(1, Count(arrows.Arrows, ThreatArrowKind.Damage));
        }

        [Test]
        public void A_robot_that_aims_again_after_a_hit_shows_only_its_red_arrow()
        {
            var arrows = new ThreatIndicators(new PresentationSettings { DamageArrowSeconds = 100f });
            SimRig rig = SoldierInOpenRoom(arrows);
            Robot soldier = rig.Robot(1);
            LookBeside(rig, soldier, 90f);
            Func<int> damaged = TrackDamage(rig);
            Assert.IsTrue(rig.StepUntil(() => damaged() > 0, 30));
            Assert.AreEqual(1, Count(arrows.Arrows, ThreatArrowKind.Damage));
            Assert.IsTrue(rig.StepUntil(() => soldier.State == RobotState.Aiming, 30), "nouvelle visée");

            ThreatArrow red = Single(arrows.Arrows, ThreatArrowKind.Aiming);
            Assert.AreEqual(1, arrows.Arrows.Count, "une seule flèche pour ce robot, la rouge");
            Assert.AreEqual(soldier.Id, red.RobotId);

            // La visée finie, la blanche du même tireur revient tant que sa durée court.
            Assert.IsTrue(rig.StepUntil(() => soldier.State != RobotState.Aiming, 30));
            Assert.AreEqual(1, Count(arrows.Arrows, ThreatArrowKind.Damage));
        }

        [Test]
        public void White_arrows_are_cleared_when_the_player_dies_and_when_the_player_recovers()
        {
            var settings = new PresentationSettings { DamageArrowSeconds = 1000f };
            var onDeath = new ThreatIndicators(settings);
            var onRecovery = new ThreatIndicators(settings);
            SimRig rig = SoldierInOpenRoom(onDeath);
            bool died = false, recovered = false;
            Action<IReadOnlyList<GameEvent>> track = rig.AfterStep;
            rig.AfterStep = events =>
            {
                track(events);
                bool deathStep = false;
                foreach (GameEvent e in events)
                {
                    deathStep |= e.Kind == GameEventKind.PlayerDied;
                    recovered |= e.Kind == GameEventKind.PlayerRecovered;
                }

                died |= deathStep;

                // Le second jeu de flèches ne voit pas la mort : seule la récupération peut l'effacer.
                if (!deathStep)
                {
                    onRecovery.Update(rig.Sim.Robots, events, rig.Pose.Position, rig.Pose.Rotation, Portrait, 0f);
                }
            };
            LookBeside(rig, rig.Robot(1), 90f);
            Func<int> damaged = TrackDamage(rig);
            Assert.IsTrue(rig.StepUntil(() => damaged() > 0, 30));
            Assert.AreEqual(1, Count(onDeath.Arrows, ThreatArrowKind.Damage));

            Assert.IsTrue(rig.StepUntil(() => died, 600), "le joueur immobile finit par mourir");
            Assert.AreEqual(0, Count(onDeath.Arrows, ThreatArrowKind.Damage), "effacées à la mort");
            Assert.AreEqual(1, Count(onRecovery.Arrows, ThreatArrowKind.Damage), "la mort n'a pas été vue");

            Assert.IsTrue(rig.StepUntil(() => recovered, 120));
            Assert.AreEqual(0, Count(onRecovery.Arrows, ThreatArrowKind.Damage), "effacées à la récupération");
        }

        [Test]
        public void Squad_threats_follow_the_same_rules_from_aiming_robots_and_reported_damage()
        {
            var settings = new PresentationSettings();
            var arrows = new ThreatIndicators(settings);
            Vector3 eye = new Vector3(0f, 1.6f, 0f);
            var aiming = new List<AimingThreat> { new AimingThreat(1, new Vector3(0f, 1f, -3f), 0.25f), new AimingThreat(2, new Vector3(0f, 1f, 4f), 0.5f) };
            arrows.Damaged(1, new Vector3(0f, 1.2f, -3f));
            arrows.Damaged(3, new Vector3(3f, 1.2f, 0f));
            arrows.Update(aiming, eye, Quaternion.Identity, Portrait, 0f);
            Assert.AreEqual((ThreatArrowKind.Aiming, 1u, 0.25f), (arrows.Arrows[0].Kind, arrows.Arrows[0].RobotId, arrows.Arrows[0].Strength), "derrière : flèche rouge");
            Assert.AreEqual((ThreatArrowKind.AimingInView, 2u), (arrows.Arrows[1].Kind, arrows.Arrows[1].RobotId), "devant : marque au bord");
            Assert.AreEqual((ThreatArrowKind.Damage, 3u, 1f), (arrows.Arrows[2].Kind, arrows.Arrows[2].RobotId, arrows.Arrows[2].Strength), "la rouge d'abord : pas de blanche pour le robot 1");
            Assert.AreEqual(3, arrows.Arrows.Count);

            arrows.Update(Array.Empty<AimingThreat>(), eye, Quaternion.Identity, Portrait, settings.DamageArrowSeconds * 0.5f);
            Assert.AreEqual(2, Count(arrows.Arrows, ThreatArrowKind.Damage), "visée finie : la blanche du robot 1 revient");
            Assert.AreEqual(0.5f, arrows.Arrows[0].Strength, 1e-4f, "elle s'efface avec le temps");

            arrows.ClearDamage();
            arrows.Update(aiming, eye, Quaternion.Identity, Portrait, 0f);
            Assert.AreEqual(0, Count(arrows.Arrows, ThreatArrowKind.Damage), "mise à terre : plus de blanche");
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
