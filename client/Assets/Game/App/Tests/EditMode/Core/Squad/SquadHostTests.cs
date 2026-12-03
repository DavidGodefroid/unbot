using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>L'hôte de géométrie en escouade (section 5, ADR 0014) : simulation des robots, envois,
    /// réponse à ses propres tirs reçus, prise et perte de l'hôte, reprise après migration.</summary>
    public sealed class SquadHostTests
    {
        [Test]
        public void The_host_reports_the_scan_places_the_group_and_sends_its_robots()
        {
            var rig = new Rig(YawFrame.Identity, "u1");
            rig.Match.Arrive(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Scanning });
            rig.Match.Arrive(new ServerFrameMessage { Players = new[] { new PlayerStateMessage { Seat = 2, Position = new Vector3(1.5f, 1.6f, -3.2f) } } });
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());
            Assert.IsTrue(rig.Session.IsHost);
            Assert.AreEqual(1, rig.Remote.HostChanges, "l'horloge des robots repart à chaque changement d'hôte");
            PlacementReportMessage scan = rig.Match.SentOf<PlacementReportMessage>().Single();
            Assert.AreEqual(rig.Yard.PlayableArea, scan.PlayableAreaM2, 1e-3f);

            rig.Arrive(Encounter());
            rig.Step(Standing());
            PlacementReportMessage placed = rig.Match.SentOf<PlacementReportMessage>().Last();
            CollectionAssert.AreEquivalent(new uint[] { 1, 2 }, placed.Robots.Select(r => r.RobotId).ToArray());
            RobotSnapshotMessage snapshot = rig.Match.SentOf<RobotSnapshotMessage>().Last();
            Assert.AreEqual(2, snapshot.Robots.Count);
            Assert.AreEqual(2, rig.Session.Robots.Count, "l'hôte affiche sa propre simulation");
            Assert.AreNotSame(rig.Session.HostSimulation.Poses[0], snapshot.Robots[0], "une copie part au transport");
        }

        [Test]
        public void The_host_answers_its_robots_shots_at_it_only_once_the_server_relays_them()
        {
            var rig = new Rig(YawFrame.Identity, "u1");
            RobotFireIntentMessage shot = HostShotAtItself(rig);
            rig.Step(Standing());
            Assert.IsEmpty(rig.Match.SentOf<DamageReportMessage>(), "pas de réponse avant que le serveur accepte le tir");
            Assert.IsEmpty(rig.Session.IncomingShots);

            rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Relayed(shot) } });
            rig.Step(Standing());
            DamageReportMessage report = rig.Match.SentOf<DamageReportMessage>().Single();
            Assert.AreEqual(shot.RobotId, report.RobotId);
            Assert.AreEqual(shot.ShotSeq, report.ShotSeq);
            Assert.IsFalse(report.Blocked, "debout à découvert : touché");
            Assert.AreEqual(shot.RobotId, rig.Session.IncomingShots.Single().RobotId, "retour (son, flèche) du tir accepté");
        }

        [Test]
        public void Without_a_relay_the_host_never_answers_its_robots_shot_at_it_even_after_a_refusal()
        {
            // Le client ne lit pas MatchError : ce qui protège l'hôte d'un tir refusé, c'est l'absence de relais.
            var rig = new Rig(YawFrame.Identity, "u1");
            HostShotAtItself(rig);
            rig.Arrive(new MatchErrorMessage { Code = "FIRE_RATE", Detail = "cadence ou temps de visée du robot" });
            for (int i = 0; i < 30; i++)
            {
                rig.Step(Standing());
                Assert.IsEmpty(rig.Session.IncomingShots, "ni son ni flèche pour un tir non relayé (pas " + i + ")");
            }

            Assert.IsEmpty(rig.Match.SentOf<DamageReportMessage>(), "un tir non relayé n'attend aucune réponse (sinon UNKNOWN_SHOT)");
        }

        /// <summary>L'hôte prend la main et fait tourner ses robots jusqu'au premier tir qui le vise.</summary>
        private static RobotFireIntentMessage HostShotAtItself(Rig rig)
        {
            rig.Arrive(Encounter());
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            for (int i = 0; i < 30 * 12 && rig.Match.SentOf<RobotFireIntentMessage>().Count(f => f.TargetSeat == 1) == 0; i++)
            {
                rig.Step(Standing());
            }

            RobotFireIntentMessage shot = rig.Match.SentOf<RobotFireIntentMessage>().First(f => f.TargetSeat == 1);
            Assert.IsEmpty(rig.Match.SentOf<DamageReportMessage>(), "l'hôte ne répond pas à son propre tir avant le serveur");
            Assert.IsEmpty(rig.Session.IncomingShots);
            return shot;
        }

        /// <summary>Le tir tel que le serveur le relaie après l'avoir accepté : siège seulement (ADR 0010).</summary>
        private static RobotFireIntentMessage Relayed(RobotFireIntentMessage shot) => new RobotFireIntentMessage
        {
            RobotId = shot.RobotId, Muzzle = shot.Muzzle, ShotSeq = shot.ShotSeq, TargetSeat = shot.TargetSeat,
        };

        [Test]
        public void The_server_health_of_the_robots_reaches_the_host_simulation()
        {
            var rig = new Rig(YawFrame.Identity, "u1");
            rig.Arrive(Encounter());
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());
            rig.Arrive(new ServerFrameMessage { Kills = new[] { new KillConfirmedMessage { RobotId = 2, BySeat = 2 } } });
            bool destroyed = false;
            for (int i = 0; i < 30 * 3 && !destroyed; i++) // le largage rend le robot invulnérable un moment
            {
                rig.Step(Standing());
                destroyed = rig.Session.Robots.Any(r => r.Pose.RobotId == 2 && r.Pose.State == RobotState.Destroyed);
            }

            Assert.IsTrue(destroyed, "le kill du serveur détruit le robot dans la simulation de l'hôte");
            Assert.AreEqual(RobotState.Destroyed, rig.Match.SentOf<RobotSnapshotMessage>().Last().Robots.Single(r => r.RobotId == 2).State);
        }

        [Test]
        public void A_guest_promoted_by_a_migration_resumes_the_robots_where_they_were()
        {
            var guest = new YawFrame(0.52f, new Vector3(2f, 0, -1f));
            var rig = new Rig(guest, "u2");
            rig.Arrive(Encounter());
            rig.Arrive(new ServerFrameMessage
            {
                RobotsDamaged = new[] { new RobotDamagedMessage { RobotId = 1, Health = 55 } },
                Kills = new[] { new KillConfirmedMessage { RobotId = 2, BySeat = 1 } },
            });
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());
            Assert.IsFalse(rig.Session.IsHost);

            var snapshot = new RobotSnapshotMessage
            {
                Tick = 400,
                Robots = new[]
                {
                    new RobotPoseData { RobotId = 1, Position = new Vector3(0, 0, 2), Yaw = 0.3f, State = RobotState.InCover, TargetSeat = 2 },
                    new RobotPoseData { RobotId = 2, Position = new Vector3(1, 0, 3), State = RobotState.Destroyed },
                },
            };
            rig.Match.Disconnected.Add(1);
            rig.Arrive(new HostMigrationMessage { NewHostSeat = 2, NewHostUserId = "u2", LastSnapshot = snapshot });
            rig.Match.SetHost("u2");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());

            Assert.IsTrue(rig.Session.IsHost);
            Assert.AreEqual(1, rig.Session.Resumed, "un robot détruit n'est pas repris");
            Assert.AreEqual(55, rig.Session.HostSimulation.Robots.Find(1).Health, "vie du serveur");
            SquadRobotView robot = rig.Session.Robots.Single(r => r.Pose.RobotId == 1);
            Assert.AreNotEqual(RobotState.Arriving, robot.Pose.State, "aucune nouvelle arrivée");
            Assert.Less(Vector3.Distance(guest.SquadToLocal(new Vector3(0, 0, 2)), robot.Pose.Position), 0.2f, "repris là où il était");
            RobotSnapshotMessage sent = rig.Match.SentOf<RobotSnapshotMessage>().Last();
            Assert.Greater(sent.Tick, 400u, "le compteur de pas reprend celui de l'instantané");
            Assert.Less(Vector3.Distance(new Vector3(0, 0, 2), sent.Robots[0].Position), 0.2f, "envoyé dans le repère de l'escouade");
        }

        [Test]
        public void Losing_the_host_role_stops_the_simulation()
        {
            var rig = new Rig(YawFrame.Identity, "u1");
            rig.Arrive(Encounter());
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());
            rig.Match.SetHost("u2");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            int sent = rig.Match.SentOf<RobotSnapshotMessage>().Count;
            rig.Step(Standing());
            Assert.IsFalse(rig.Session.IsHost);
            Assert.AreEqual(sent, rig.Match.SentOf<RobotSnapshotMessage>().Count, "plus aucun robot envoyé");
            Assert.AreEqual(2, rig.Remote.HostChanges);
            rig.Session.Detach();
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());
            Assert.IsFalse(rig.Session.IsHost, "détachée : n'écoute plus le transport");
        }

        private static WaveStateMessage Encounter() => new WaveStateMessage
        {
            Wave = 1, Phase = MatchPhase.Encounter, ThreatLevel = 3,
            Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = RobotType.Soldier }, new RobotSpawnData { RobotId = 2, Type = RobotType.Scout } },
        };
    }
}
