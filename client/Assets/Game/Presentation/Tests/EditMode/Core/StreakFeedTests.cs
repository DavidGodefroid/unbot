using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class StreakFeedTests
    {
        private static (SimRig Rig, StreakFeed Feed) Rig(long xp = 0, FakeBackendMode mode = FakeBackendMode.Online)
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            var rig = new SimRig(room, mode, new GameSimulationOptions { TotalXp = xp });
            var feed = new StreakFeed(rig.Settings, rig.Sim);
            rig.AfterStep = events => feed.Update(events, (float)GameSimulation.StepSeconds);
            return (rig, feed);
        }

        /// <summary>Joue jusqu'à la destruction du groupe et rend le premier message vu.</summary>
        private static string ClearGroup(SimRig rig, StreakFeed feed)
        {
            var player = new SimulatedPlayer(rig.Sim, rig.Pose, rig.Geometry, rig.Config, 5);
            string toast = null;
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.EncounterPhase == EncounterPhase.Active, 10));
            for (int i = SimRig.Steps(120); i > 0 && rig.Sim.EncounterPhase == EncounterPhase.Active; i--)
            {
                rig.Step(player.Next());
                toast ??= feed.ToastKey;
            }

            Assert.AreEqual(EncounterPhase.Intermission, rig.Sim.EncounterPhase);
            return toast;
        }

        [Test]
        public void Best_kills_are_ranked_by_points_and_pass_to_the_end_of_streak_screen_at_death()
        {
            var (rig, feed) = Rig();
            rig.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Soldier });
            ClearGroup(rig, feed);
            Assert.AreEqual(2, feed.StreakKills);
            GameEvent[] destroyed = rig.Log.Where(e => e.Kind == GameEventKind.RobotDestroyed).OrderByDescending(e => e.Amount).ToArray();
            Assert.AreEqual(destroyed.Select(e => e.Amount).ToArray(), feed.Kills.Take(2).Select(k => k.Points).ToArray());
            Assert.AreEqual((RobotType)destroyed[0].Detail, feed.Kills[0].Type);
            Assert.AreEqual(RobotType.Soldier, feed.Kills[0].Type, "le Soldat vaut plus que l'Éclaireur");
            Assert.AreEqual(0, feed.Kills[2].Points, "case vide");
            Assert.AreEqual(TextKey.RobotSoldier, StreakFeed.RobotKeyOf(feed.Kills[0].Type));

            // Plus de défense : la série se termine ; ses meilleurs kills passent à l'écran de récupération.
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier, RobotType.Soldier });
            KillEntry[] before = feed.Kills.ToArray();
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Recovering, 240));
            CollectionAssert.AreEqual(before, feed.LastStreakKills.ToArray());
            Assert.IsTrue(feed.Kills.All(k => k.Points == 0), "nouvelle série");
            Assert.IsTrue(feed.LastStreakRecord, "première série enregistrée : record");
        }

        [Test]
        public void A_streak_played_offline_is_never_a_record()
        {
            var (rig, feed) = Rig(mode: FakeBackendMode.Offline);
            rig.Backend.QueueEncounter(new[] { RobotType.Scout });
            ClearGroup(rig, feed);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Phase == GameState.Recovering, 300));
            Assert.Greater(feed.LastStreakKills[0].Points, 0);
            Assert.IsFalse(feed.LastStreakRecord);
        }

        [Test]
        public void A_level_reached_shows_a_brief_message_that_goes_away()
        {
            var (rig, feed) = Rig(SimRig.Balance.Progression.XpPerLevelFactor - 1);
            rig.Backend.QueueEncounter(new[] { RobotType.Scout });
            Assert.AreEqual(TextKey.ToastLevelUp, ClearGroup(rig, feed));
            Assert.IsTrue(rig.StepUntil(() => feed.ToastKey == null, rig.Settings.ToastSeconds + 0.1));
        }

        [Test]
        public void A_weapon_crate_picked_up_says_which_weapon_is_lent_and_with_how_much_ammo()
        {
            var (rig, feed) = Rig();
            rig.Backend.QueueEncounter(new[] { RobotType.Scout }, WeaponId.AssaultRifle);
            Assert.IsTrue(rig.StepUntil(() => rig.Sim.Pickups.Count == 1, 10));
            Vector3 crate = rig.Sim.Pickups[0].Position;
            rig.Pose.Position = new Vector3(crate.X, 1.6f, crate.Z);
            Assert.IsTrue(rig.StepUntil(() => feed.ToastKey != null, 2));
            Assert.AreEqual(TextKey.ToastWeaponLoaned, feed.ToastKey);
            Assert.AreEqual(TextKey.WeaponAssaultRifle, feed.ToastWeaponKey);
            Assert.AreEqual(rig.Sim.ReserveOf(WeaponId.AssaultRifle) + rig.Sim.MagazineOf(WeaponId.AssaultRifle), feed.ToastNumber, "munitions prêtées");
        }
    }
}
