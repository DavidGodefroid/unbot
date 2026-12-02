using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    public sealed class SquadFrameTests
    {
        /// <summary>Du repère du nouveau joueur J vers celui de l'hôte H : X_H = T × X_J.</summary>
        private static readonly SquadTransform JoinerToHost = new SquadTransform(Rad(37), new Vector3(2.5f, 0, -1.2f));

        [Test]
        public void InverseUndoesApply()
        {
            var p = new Vector3(1, 2, 3);
            Assert.Less(Vector3.Distance(p, JoinerToHost.Inverse().Apply(JoinerToHost.Apply(p))), 1e-5f);
            Assert.Less(Vector3.Distance(p, JoinerToHost.Apply(JoinerToHost.Inverse().Apply(p))), 1e-5f);
        }

        [Test]
        public void ThenComposesInOrder()
        {
            var second = new SquadTransform(Rad(-120), new Vector3(-4, 0.5f, 7));
            var p = new Vector3(-0.3f, 1.1f, 2.2f);
            Assert.Less(Vector3.Distance(second.Apply(JoinerToHost.Apply(p)), JoinerToHost.Then(second).Apply(p)), 1e-5f);

            SquadTransform none = JoinerToHost.Then(JoinerToHost.Inverse());
            Assert.AreEqual(0f, none.Yaw, 1e-6f);
            Assert.Less(none.Translation.Length(), 1e-5f);
        }

        [Test]
        public void YawRotationAndDirectionAgree()
        {
            // Un robot de lacet y regarde vers (sin y, 0, cos y) ; après T, son lacet transformé
            // doit regarder vers la direction transformée.
            const float yaw = 2.9f;
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, Interpolation.FromYaw(yaw));
            Vector3 expected = JoinerToHost.ApplyDirection(forward);
            Vector3 actual = Vector3.Transform(Vector3.UnitZ, Interpolation.FromYaw(JoinerToHost.ApplyYaw(yaw)));
            Assert.Less(Vector3.Distance(expected, actual), 1e-5f);
            Vector3 rotated = Vector3.Transform(Vector3.UnitZ, JoinerToHost.Apply(Interpolation.FromYaw(yaw)));
            Assert.Less(Vector3.Distance(expected, rotated), 1e-5f);
        }

        /// <summary>
        /// Test obligatoire de l'annexe G : deux repères décalés d'une transformation connue. L'hôte
        /// simule des robots dans son repère ; le nouveau joueur les reçoit par ServerFrame (codec,
        /// interpolation) et les affiche dans le sien. Ramenés dans le repère de l'hôte, ils
        /// coïncident à 1 mm près. Les positions sont prises au centimètre : la forme compacte de
        /// l'ADR 0008 arrondit au centimètre, ce qui ferait à lui seul jusqu'à 8,7 mm d'écart.
        /// </summary>
        [Test]
        public void RobotsSeenByTheJoinerCoincideWithTheHostsWithinOneMillimetre()
        {
            var random = new Random(22);
            var robots = new List<CompactRobotPoseData>();
            for (uint id = 1; id <= 12; id++)
            {
                robots.Add(new CompactRobotPoseData
                {
                    RobotId = id,
                    XCm = random.Next(-800, 800),
                    YCm = random.Next(0, 250),
                    ZCm = random.Next(-800, 800),
                    YawCdeg = random.Next(-17999, 18000),
                });
            }

            byte[] wire = MatchCodec.Encode(new ServerFrameMessage
            {
                Tick = 30,
                Robots = new CompactRobotSnapshotMessage { Tick = 30, Robots = robots, Full = true },
            });
            Assert.IsTrue(MatchCodec.TryDecode(17, wire, out IMatchMessage received));

            var joinerFrame = new FixedSquadFrame();
            joinerFrame.Set(JoinerToHost);
            var interpolator = new RobotInterpolator();
            interpolator.Add(((ServerFrameMessage)received).Robots, 5);
            var views = new List<RobotView>();
            Assert.AreEqual(12, interpolator.Sample(5, views));

            SquadTransform squadToLocal = joinerFrame.LocalToSquad.Inverse();
            for (int i = 0; i < views.Count; i++)
            {
                RobotView local = SquadFrames.ToLocal(views[i], squadToLocal);
                Vector3 atHost = Compact.Position(robots[i]);
                Assert.AreNotEqual(atHost, local.Position, "le joueur ne voit pas les coordonnées de l'hôte");
                Vector3 backInHost = JoinerToHost.Apply(local.Position);
                Assert.Less(Vector3.Distance(atHost, backInHost), 0.001f, "robot " + robots[i].RobotId);
                float yawError = (float)Math.IEEERemainder(JoinerToHost.ApplyYaw(local.Yaw) - Compact.FromCentidegrees(robots[i].YawCdeg), 2 * Math.PI);
                Assert.AreEqual(0f, yawError, 1e-4f);
            }
        }

        [Test]
        public void JoinerPoseReachesTheHostInItsFrameWithinOneMillimetre()
        {
            var localPose = new PlayerStateMessage { Tick = 3, Position = new Vector3(0.7f, 1.6f, -2.3f), Rotation = Interpolation.FromYaw(0.4f) };
            PlayerStateMessage sent = SquadFrames.ToSquad(localPose, JoinerToHost);
            Assert.IsTrue(MatchCodec.TryDecode(1, MatchCodec.Encode(sent), out IMatchMessage m));

            var atHost = (PlayerStateMessage)m;
            Assert.Less(Vector3.Distance(JoinerToHost.Apply(localPose.Position), atHost.Position), 0.001f);
            Assert.AreEqual(0.4f + Rad(37), Interpolation.ToYaw(atHost.Rotation), 1e-4f);

            ShotClaimMessage shot = SquadFrames.ToSquad(new ShotClaimMessage { Origin = localPose.Position, Direction = Vector3.UnitZ, ShotSeq = 4 }, JoinerToHost);
            Assert.Less(Vector3.Distance(JoinerToHost.ApplyDirection(Vector3.UnitZ), shot.Direction), 1e-6f);
            Assert.AreEqual(1f, shot.Direction.Length(), 1e-6f, "une direction n'est pas translatée");
            Assert.AreEqual(4u, shot.ShotSeq);
        }

        [Test]
        public void TeammateSeenByTheJoinerIsConvertedInPositionAndRotation()
        {
            // Vue rendue dans le repère de l'escouade (celui de l'hôte), affichée dans celui du joueur.
            SquadTransform hostToJoiner = JoinerToHost.Inverse();
            var squad = new TeammateView(new PlayerStateMessage { Seat = 2 }, new Vector3(3, 1.5f, -2), Interpolation.FromYaw(0.9f), true);
            TeammateView local = SquadFrames.ToLocal(squad, hostToJoiner);

            Assert.Less(Vector3.Distance(hostToJoiner.Apply(squad.Position), local.Position), 1e-6f, "position convertie");
            Assert.AreEqual(Interpolation.ToYaw(Interpolation.FromYaw(0.9f - Rad(37))), Interpolation.ToYaw(local.Rotation), 1e-5f, "rotation convertie");
            Assert.Less(Vector3.Distance(squad.Position, JoinerToHost.Apply(local.Position)), 1e-5f, "retour au repère de l'hôte");
            Assert.AreEqual(2u, local.State.Seat);
            Assert.IsTrue(local.Extrapolated);
        }

        [Test]
        public void TeammateStateIsConvertedToTheLocalFrameToo()
        {
            SquadTransform hostToJoiner = JoinerToHost.Inverse();
            var inSquad = new Vector3(3, 1.5f, -2);
            var state = new PlayerStateMessage
            {
                Seat = 3, InCover = true, Position = inSquad, Rotation = Interpolation.FromYaw(0.9f),
                PositionCm = Compact.ToCompact(inSquad), YawCdeg = Compact.ToCentidegrees(0.9f),
            };
            var squad = new TeammateView(state, inSquad, state.Rotation, false);
            TeammateView local = SquadFrames.ToLocal(squad, hostToJoiner);

            Assert.Less(Vector3.Distance(hostToJoiner.Apply(inSquad), local.State.Position), 1e-5f, "position de l'état convertie");
            Assert.Less(Vector3.Distance(local.Position, local.State.Position), 1e-5f, "état et pose interpolée dans le même repère");
            Assert.AreEqual(Interpolation.ToYaw(local.Rotation), Interpolation.ToYaw(local.State.Rotation), 1e-5f, "rotation de l'état convertie");
            Assert.Less(Vector3.Distance(hostToJoiner.Apply(inSquad), Compact.ToMeters(local.State.PositionCm)), 0.011f, "pose compacte convertie");
            Assert.AreEqual(Interpolation.ToYaw(local.Rotation), Compact.FromCentidegrees(local.State.YawCdeg), 1e-3f, "lacet compact converti");
            Assert.AreEqual(3u, local.State.Seat);
            Assert.IsTrue(local.State.InCover);
            Assert.AreSame(state, squad.State, "la vue reçue n'est pas modifiée");
            Assert.AreEqual(inSquad, state.Position);
        }

        [Test]
        public void TeammateViewWithoutStateStaysWithoutState()
        {
            var squad = new TeammateView(null, new Vector3(1, 0, 1), Quaternion.Identity, false);
            TeammateView local = SquadFrames.ToLocal(squad, JoinerToHost.Inverse());
            Assert.IsNull(local.State);
        }

        [Test]
        public void RobotShotsAndWaveObjectsAreShownInTheLocalFrame()
        {
            SquadTransform hostToJoiner = JoinerToHost.Inverse();
            var intent = new RobotFireIntentMessage { RobotId = 4, TargetUserId = "u-2", Muzzle = new Vector3(1, 1.2f, 3), ShotSeq = 9 };
            RobotFireIntentMessage localIntent = SquadFrames.ToLocal(intent, hostToJoiner);
            Assert.Less(Vector3.Distance(hostToJoiner.Apply(intent.Muzzle), localIntent.Muzzle), 1e-6f);
            Assert.AreEqual((4u, "u-2", 9u), (localIntent.RobotId, localIntent.TargetUserId, localIntent.ShotSeq));

            var wave = new WaveStateMessage
            {
                Phase = MatchPhase.Encounter, Wave = 2, Seed = 7, NextWaveInMs = 5,
                Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = RobotType.Brute } },
                Pickups = new[] { new PickupData { PickupId = 3, Type = PickupType.WeaponCrate, Position = new Vector3(-2, 0, 4), Weapon = WeaponId.SniperRifle } },
            };
            WaveStateMessage localWave = SquadFrames.ToLocal(wave, hostToJoiner);
            Assert.Less(Vector3.Distance(hostToJoiner.Apply(wave.Pickups[0].Position), localWave.Pickups[0].Position), 1e-6f);
            Assert.AreEqual((3u, PickupType.WeaponCrate, WeaponId.SniperRifle), (localWave.Pickups[0].PickupId, localWave.Pickups[0].Type, localWave.Pickups[0].Weapon));
            Assert.AreEqual((MatchPhase.Encounter, 2u, 7UL, 5u), (localWave.Phase, localWave.Wave, localWave.Seed, localWave.NextWaveInMs));
            Assert.AreSame(wave.Spawns, localWave.Spawns);
            Assert.AreEqual(new Vector3(-2, 0, 4), wave.Pickups[0].Position, "le message reçu n'est pas modifié");
        }

        [Test]
        public void FramesAnnounceTheirChanges()
        {
            var frame = new FixedSquadFrame();
            Assert.AreEqual(ColocalizationState.NotAligned, frame.State);
            int changes = 0;
            frame.Changed += _ => changes++;
            frame.Set(JoinerToHost);
            frame.Set(SquadTransform.Identity);
            Assert.AreEqual(2, changes);
            Assert.AreEqual(2, frame.Version);
            Assert.AreEqual(ColocalizationState.Aligned, frame.State);

            var identity = new IdentitySquadFrame();
            identity.Changed += _ => changes++;
            Assert.AreEqual(SquadTransform.Identity, identity.LocalToSquad);
            Assert.AreEqual(ColocalizationState.Aligned, identity.State);
        }

        [Test]
        public void ColocalizationProviderUsesTheCurrentFrame()
        {
            var frame = new FixedSquadFrame();
            var provider = new SquadFrameColocalization(frame);
            var p = new Vector3(1, 0, 1);
            Assert.AreEqual(p, provider.LocalToSquad(p));

            frame.Set(JoinerToHost);
            Assert.Less(Vector3.Distance(JoinerToHost.Apply(p), provider.LocalToSquad(p)), 1e-6f);
            Assert.Less(Vector3.Distance(p, provider.SquadToLocal(provider.LocalToSquad(p))), 1e-5f);
            Pose pose = provider.SquadToLocal(provider.LocalToSquad(new Pose(p, Quaternion.Identity)));
            Assert.Less(Vector3.Distance(p, pose.Position), 1e-5f);
            Assert.Throws<ArgumentNullException>(() => _ = new SquadFrameColocalization(null));
        }

        private static float Rad(float degrees) => (float)(degrees * Math.PI / 180);
    }
}
