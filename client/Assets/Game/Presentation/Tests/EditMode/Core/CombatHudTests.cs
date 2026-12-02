using System;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class CombatHudTests
    {
        private static readonly ViewFrustum Portrait = new ViewFrustum(60f, 0.5f);

        private static (SimRig Rig, CombatHud Hud) Rig(long xp = 0)
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            var rig = new SimRig(room, options: new GameSimulationOptions { TotalXp = xp });
            var hud = new CombatHud(rig.Config, rig.Settings, rig.Sim);
            rig.AfterStep = _ => hud.Update(rig.Pose.Position, rig.Pose.Rotation, Portrait);
            return (rig, hud);
        }

        private static SimulatedPlayer Player(SimRig rig, bool collects = true)
        {
            return new SimulatedPlayer(rig.Sim, rig.Pose, rig.Geometry, rig.Config, 5, new SimulatedPlayerOptions { CollectsPickups = collects });
        }

        [Test]
        public void The_three_weapons_show_their_access_ammo_and_unlock_level_and_only_the_sniper_rifle_zooms()
        {
            var (rig, hud) = Rig();
            rig.Step();
            Assert.AreEqual(new[] { WeaponId.Pistol, WeaponId.AssaultRifle, WeaponId.SniperRifle }, hud.Weapons.Select(w => w.Weapon).ToArray());
            Assert.AreEqual(WeaponAccess.Unlocked, hud.Weapons[0].Access);
            Assert.AreEqual(-1, hud.Weapons[0].Reserve, "pistolet : réserve illimitée");
            Assert.AreEqual(rig.Config.Weapons[WeaponId.Pistol].Magazine, hud.Weapons[0].Magazine);
            Assert.AreEqual(WeaponAccess.Locked, hud.Weapons[1].Access);
            Assert.AreEqual(rig.Config.Weapons[WeaponId.AssaultRifle].UnlockLevel, hud.Weapons[1].UnlockLevel);
            Assert.AreEqual(WeaponAccess.Locked, hud.Weapons[2].Access);
            Assert.AreEqual(rig.Config.Weapons[WeaponId.SniperRifle].UnlockLevel, hud.Weapons[2].UnlockLevel);
            Assert.IsFalse(hud.ZoomAvailable);

            (rig, hud) = Rig(10_000_000);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Combat, 5));
            Assert.IsTrue(hud.Weapons.All(w => w.Access == WeaponAccess.Unlocked));
            Assert.GreaterOrEqual(hud.Weapons[2].Reserve, 0);
            rig.Step(new PlayerInput(switchTo: WeaponId.SniperRifle));
            Assert.IsTrue(hud.IsSwitching);
            Assert.IsTrue(rig.StepUntil(() => !hud.IsSwitching, 2));
            Assert.AreEqual(WeaponId.SniperRifle, hud.Equipped);
            Assert.IsTrue(hud.ZoomAvailable);
            Assert.IsFalse(hud.Zoomed);
            rig.Step(new PlayerInput(zoom: true));
            Assert.IsTrue(hud.Zoomed);
        }

        [Test]
        public void A_weapon_crate_has_a_marker_with_its_distance_and_once_collected_lends_its_weapon()
        {
            var (rig, hud) = Rig();
            rig.Backend.QueueEncounter(new[] { RobotType.Scout }, WeaponId.AssaultRifle);
            Assert.IsTrue(rig.StepUntil(() => hud.MarkerCount == 1, 10));
            PickupMarker marker = hud.Markers[0];
            Vector3 crate = rig.Sim.Pickups[0].Position;
            Assert.AreEqual(PickupType.WeaponCrate, marker.Type);
            float flat = Vector2.Distance(new Vector2(crate.X, crate.Z), new Vector2(rig.Pose.Position.X, rig.Pose.Position.Z));
            Assert.AreEqual((int)MathF.Round(flat), marker.DistanceMeters);

            // Dans le cadre : sa position projetée ; dans le dos : une flèche de bord.
            rig.Pose.LookAt(crate);
            rig.Step();
            Assert.IsTrue(hud.Markers[0].OnScreen);
            Assert.AreEqual(0f, hud.Markers[0].Screen.X, 1e-3f);
            rig.Pose.LookAt(rig.Pose.Position + (rig.Pose.Position - crate));
            rig.Step();
            Assert.IsFalse(hud.Markers[0].OnScreen);
            Assert.AreEqual(1f - rig.Settings.ArrowEdgeMargin, MathF.Max(MathF.Abs(hud.Markers[0].Screen.X), MathF.Abs(hud.Markers[0].Screen.Y)), 1e-3f);

            rig.Pose.Position = new Vector3(crate.X, 1.6f, crate.Z);
            Assert.IsTrue(rig.StepUntil(() => hud.MarkerCount == 0, 2));
            Assert.AreEqual(WeaponAccess.Loaned, hud.Weapons[1].Access);
        }

        [Test]
        public void The_wave_the_robots_left_and_the_countdown_to_the_next_group()
        {
            var (rig, hud) = Rig();
            rig.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Soldier });
            Assert.IsTrue(rig.StepUntil(() => hud.RobotsLeft == 2, 10));
            Assert.AreEqual(1, hud.Wave);
            Assert.AreEqual(0, hud.NextWaveSeconds);

            SimulatedPlayer player = Player(rig);
            for (int i = SimRig.Steps(120); i > 0 && rig.Sim.EncounterPhase != EncounterPhase.Intermission; i--)
            {
                rig.Step(player.Next());
            }

            Assert.AreEqual(EncounterPhase.Intermission, rig.Sim.EncounterPhase);
            Assert.AreEqual(0, hud.RobotsLeft);
            Assert.Greater(hud.NextWaveSeconds, 0);
            Assert.AreEqual((int)MathF.Ceiling(rig.Sim.NextGroupSeconds), hud.NextWaveSeconds);
            Assert.IsTrue(rig.StepUntil(() => hud.Wave == 2 && hud.RobotsLeft > 0, hud.NextWaveSeconds + 10));
            Assert.AreEqual(0, hud.NextWaveSeconds);
        }

        [Test]
        public void An_ordinary_frame_allocates_nothing()
        {
            var (rig, hud) = Rig();
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier }, WeaponId.SniperRifle);
            Assert.IsTrue(rig.StepUntil(() => hud.MarkerCount == 1 && hud.RobotsLeft == 1, 10));
            for (int i = 0; i < 200; i++)
            {
                // Échauffement : premières compilations et initialisations statiques.
                hud.Update(rig.Pose.Position, rig.Pose.Rotation, Portrait);
            }

            // Une collecte pendant la mesure (lancée par un autre thread de l'hôte de test) compte
            // 4 488 octets sur ce thread sous .NET 10, sans rapport avec le code mesuré : observé une
            // fois sur trois selon l'ordre des tests, jamais avec un budget de génération 0 de 512 Mo.
            // La mesure se fait donc sans collecte quand le moteur le permet (pas sous Mono).
            bool noGc = TryStartNoGcRegion();
            long allocated;
            try
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    hud.Update(rig.Pose.Position, rig.Pose.Rotation, Portrait);
                }

                allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            }
            finally
            {
                if (noGc && System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion)
                {
                    GC.EndNoGCRegion();
                }
            }

            Assert.AreEqual(0L, allocated);
        }

        private static bool TryStartNoGcRegion()
        {
            try
            {
                return GC.TryStartNoGCRegion(16L * 1024 * 1024);
            }
            catch (Exception e) when (e is NotImplementedException || e is NotSupportedException || e is InvalidOperationException)
            {
                return false;
            }
        }
    }
}
