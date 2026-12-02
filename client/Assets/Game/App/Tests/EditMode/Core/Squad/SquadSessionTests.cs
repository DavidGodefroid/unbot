using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>
    /// Le jeu d'un téléphone en escouade, contre un faux transport : scénarios du banc de #23 (tirs de
    /// robots et couverture de chacun, tirs du joueur, simulation de l'hôte, reprise après migration),
    /// avec un repère local tourné et décalé par rapport à celui de l'escouade.
    /// </summary>
    public sealed class SquadSessionTests
    {
        private const float Dt = 1f / 30;
        private static readonly YawFrame Guest = new YawFrame(0.52f, new Vector3(2f, 0, -1f));
        private static readonly Vector3 Home = new Vector3(-0.5f, 0, -3.2f);

        [Test]
        public void A_guest_shows_the_host_robots_in_its_own_frame()
        {
            var rig = new Rig(Guest);
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0.3f, RobotState.Aiming, 1, 0.5f));
            rig.Remote.Robots.Add(new SquadRobotPose(9, new Vector3(1, 0, 2), 0f, RobotState.Advancing, 0, 0f));
            rig.Step(Standing());
            rig.Step(Standing());

            SquadRobotView robot = rig.Session.Robots.Single();
            Assert.AreEqual(1u, robot.Pose.RobotId, "robot hors du groupe : pas affiché");
            Assert.AreEqual(RobotType.Soldier, robot.Type);
            Assert.Less(Vector3.Distance(Guest.SquadToLocal(new Vector3(0, 0, 2)), robot.Pose.Position), 1e-4f);
            Assert.AreEqual(0.3f - 0.52f, robot.Pose.Yaw, 1e-4f, "lacet ramené au repère local");
            Assert.AreEqual(Dt, robot.StateSeconds, 1e-6f, "temps passé dans l'état, vu d'ici");
            Assert.AreEqual(0.5f, robot.Pose.AimProgress);
        }

        [Test]
        public void Each_player_answers_robot_shots_by_its_own_line_of_sight()
        {
            var rig = new Rig(Guest);
            rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 1), Fire(1, 1, 2) } });
            rig.Step(Crouched());
            DamageReportMessage blocked = rig.Match.SentOf<DamageReportMessage>().Single();
            Assert.IsTrue(blocked.Blocked, "accroupi derrière le muret : bloqué");
            Assert.AreEqual(1u, blocked.ShotSeq, "seul le tir qui vise ce siège reçoit une réponse");
            Assert.IsTrue(rig.Session.IncomingShots.Single().Blocked);

            rig.Arrive(new ServerFrameMessage { FireIntents = new[] { Fire(1, 2, 3) } });
            rig.Step(Standing());
            DamageReportMessage hit = rig.Match.SentOf<DamageReportMessage>().Last();
            Assert.IsFalse(hit.Blocked, "debout, à découvert : touché");
            Assert.Less(Vector3.Distance(Guest.SquadToLocal(Muzzle), rig.Session.IncomingShots.Single().Muzzle), 1e-4f);
        }

        [Test]
        public void The_pose_goes_out_in_the_squad_frame_with_the_real_cover()
        {
            var rig = new Rig(Guest);
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.Aiming, 2, 0.5f));
            rig.Step(Crouched());
            PlayerStateMessage hidden = rig.Match.SentOf<PlayerStateMessage>().Last();
            Assert.IsTrue(hidden.InCover);
            Assert.Less(Vector3.Distance(new Vector3(Home.X, SquadYard.CrouchedEye, Home.Z), hidden.Position), 1e-4f);

            rig.Step(Standing());
            PlayerStateMessage exposed = rig.Match.SentOf<PlayerStateMessage>().Last();
            Assert.IsFalse(exposed.InCover, "debout : le robot voit la caméra");
            Assert.IsFalse(rig.Session.InCover);
            Assert.AreEqual(WeaponId.Pistol, exposed.Weapon);
            Assert.AreEqual(hidden.Tick + 1, exposed.Tick);
            Assert.AreEqual(0f, SquadSession.YawOf(exposed.Rotation), 1e-4f, "regard vers +Z de l'escouade");

            rig.Arrive(new ServerFrameMessage { RobotsDamaged = new[] { new RobotDamagedMessage { RobotId = 1, Health = 0 } } });
            rig.Step(Standing());
            Assert.IsTrue(rig.Match.SentOf<PlayerStateMessage>().Last().InCover, "un robot détruit ne compte plus");
        }

        [Test]
        public void A_hit_is_claimed_in_the_squad_frame_and_a_wall_stops_the_shot()
        {
            var rig = new Rig(Guest);
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.InCover, 0, 0f));
            Vector3 center = RobotBody.CenterOf(SessionRig.Balance.Robots[RobotType.Soldier], new Vector3(0, 0, 2));
            Vector3 eye = new Vector3(Home.X, SquadYard.StandingEye, Home.Z);
            rig.Step(Aim(eye, center), new WeaponInput(true, true));
            ShotClaimMessage claim = rig.Match.SentOf<ShotClaimMessage>().Single();
            Assert.AreEqual(1u, claim.RobotId);
            Assert.Less(Vector3.Distance(eye, claim.Origin), 1e-4f);
            // La balle part dans le cône de dispersion du pistolet (1°), tirée comme en solo par
            // SpreadCone et le premier tirage du hasard de tir de la session, et non dans l'axe exact.
            Pose local = rig.Frame.SquadToLocal(Aim(eye, center));
            Vector3 dispersed = SpreadCone.Sample(local.Forward, 1f, new SeededRandom(7UL, SquadSession.ShotStream));
            Vector3 expected = Vector3.Normalize(rig.Frame.LocalToSquad(local.Position + dispersed) - rig.Frame.LocalToSquad(local.Position));
            Assert.Less(Vector3.Distance(expected, claim.Direction), 1e-4f);
            Assert.Greater(Vector3.Distance(Vector3.Normalize(center - eye), claim.Direction), 1e-3f, "dispersé, pas dans l'axe");
            Assert.AreEqual(ShotHitKind.Robot, rig.Session.LastShot?.Kind);

            Pose low = Aim(new Vector3(Home.X, SquadYard.CrouchedEye, Home.Z), new Vector3(0, 0.5f, 2));
            for (int i = 0; i < 15; i++)
            {
                rig.Step(low);
            }

            rig.Step(low, new WeaponInput(true, true));
            Assert.AreEqual(ShotHitKind.World, rig.Session.LastShot?.Kind, "le tir est parti et a touché le muret");
            Assert.AreEqual(1, rig.Match.SentOf<ShotClaimMessage>().Count, "le muret arrête le tir : aucune déclaration");
        }

        [Test]
        public void A_downed_player_does_not_shoot_and_says_so()
        {
            var rig = new Rig(Guest);
            rig.Remote.Robots.Add(new SquadRobotPose(1, new Vector3(0, 0, 2), 0f, RobotState.InCover, 0, 0f));
            rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 2, RemainingMs = 45000 } } });
            Vector3 eye = new Vector3(Home.X, SquadYard.StandingEye, Home.Z);
            rig.Step(Aim(eye, new Vector3(0, 0.6f, 2)), new WeaponInput(true, true));
            Assert.IsEmpty(rig.Match.SentOf<ShotClaimMessage>());
            Assert.IsNull(rig.Session.LastShot);
            Assert.AreEqual(PlayerStatus.Downed, rig.Match.SentOf<PlayerStateMessage>().Last().Status);
            Assert.AreEqual(PlayerStatus.Downed, rig.Session.OwnStatus);
        }

        [Test]
        public void Teammates_are_shown_in_the_local_frame_with_their_status()
        {
            var rig = new Rig(Guest);
            rig.Remote.Teammates[1] = new Vector3(0, 1.6f, -3f);
            rig.Remote.Teammates[3] = new Vector3(5, 1.6f, -3f);
            rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 1, RemainingMs = 30000 } } });
            rig.Step(Standing());
            SquadTeammateView mate = rig.Session.Teammates.Single();
            Assert.AreEqual(1u, mate.Seat, "siège 3 libre : pas affiché");
            Assert.AreEqual(PlayerStatus.Downed, mate.Status);
            Assert.Less(Vector3.Distance(Guest.SquadToLocal(new Vector3(0, 1.6f, -3f)), mate.Camera), 1e-4f);
        }

        internal static readonly Vector3 Muzzle = new Vector3(0, 1.2f, 2f);

        internal static RobotFireIntentMessage Fire(uint robot, uint seat, uint seq) =>
            new RobotFireIntentMessage { RobotId = robot, TargetSeat = seat, ShotSeq = seq, Muzzle = Muzzle };

        internal static Pose Standing() => Aim(new Vector3(Home.X, SquadYard.StandingEye, Home.Z), new Vector3(Home.X, SquadYard.StandingEye, 5));

        internal static Pose Crouched() => Aim(new Vector3(Home.X, SquadYard.CrouchedEye, Home.Z), new Vector3(Home.X, SquadYard.CrouchedEye, 5));

        /// <summary>Caméra en <paramref name="eye"/> qui regarde <paramref name="target"/>, repère de l'escouade.</summary>
        internal static Pose Aim(Vector3 eye, Vector3 target)
        {
            Vector3 d = Vector3.Normalize(target - eye);
            float yaw = System.MathF.Atan2(d.X, d.Z);
            float pitch = -System.MathF.Asin(d.Y);
            return new Pose(eye, Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0));
        }

        /// <summary>Un téléphone (siège 2, sauf mention), dans une cour donnée dans le repère de l'escouade.</summary>
        internal sealed class Rig
        {
            private double _now;

            public Rig(YawFrame frame, string localUser = "u2", int level = 1, ulong seed = 7UL)
            {
                Frame = frame;
                Yard = SquadYard.Build();
                Match.LocalUserId = localUser;
                Match.Seats[1] = "u1";
                Match.Seats[2] = "u2";
                Session = new SquadSession(SessionRig.Balance, Match, Remote, frame, new FrameGeometry(Yard, frame.Inverse()), level, seed);
                Arrive(new WaveStateMessage
                {
                    Wave = 1, Phase = MatchPhase.Encounter, ThreatLevel = 3,
                    Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = RobotType.Soldier }, new RobotSpawnData { RobotId = 2, Type = RobotType.Scout } },
                });
            }

            public YawFrame Frame { get; }

            public FakeWorldGeometry Yard { get; }

            public FakeSquadMatch Match { get; } = new FakeSquadMatch();

            public FakeRemote Remote { get; } = new FakeRemote();

            public SquadSession Session { get; }

            public void Arrive(IMatchMessage message) => Match.Arrive(message);

            /// <summary>Un pas, la caméra donnée dans le repère de l'escouade.</summary>
            public void Step(Pose squadCamera, WeaponInput input = default)
            {
                _now += Dt;
                Session.Step(Dt, _now, Frame.SquadToLocal(squadCamera), input);
            }
        }

        internal sealed class FakeRemote : ISquadRemote
        {
            public List<SquadRobotPose> Robots { get; } = new List<SquadRobotPose>();

            public Dictionary<uint, Vector3> Teammates { get; } = new Dictionary<uint, Vector3>();

            public int HostChanges { get; private set; }

            public int Received { get; private set; }

            public void Receive(IMatchMessage message, double localSeconds) => Received++;

            public void HostChanged(double localSeconds) => HostChanges++;

            public int SampleRobots(double localSeconds, List<SquadRobotPose> results)
            {
                results.AddRange(Robots);
                return Robots.Count;
            }

            public bool TrySampleTeammate(uint seat, double localSeconds, out Vector3 position) => Teammates.TryGetValue(seat, out position);
        }
    }
}
