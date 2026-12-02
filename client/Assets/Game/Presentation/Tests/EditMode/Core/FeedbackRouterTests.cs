using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class FeedbackRouterTests
    {
        private sealed class Recorder : IFeedbackOutput
        {
            public List<FeedbackCue> Cues { get; } = new List<FeedbackCue>();

            public void Play(in FeedbackCue cue) => Cues.Add(cue);
        }

        private static (FeedbackRouter Router, Recorder Output, PlayerSettings Player) Router()
        {
            var output = new Recorder();
            var player = new PlayerSettings();
            return (new FeedbackRouter(SimRig.Balance.Robots, SimRig.Balance.Safety, player, output), output, player);
        }

        private static FeedbackCue Single(GameEventKind kind, uint id = 0, int detail = 0, WeaponId weapon = default, RobotType? robot = null)
        {
            var (router, output, _) = Router();
            router.Route(new FeedbackEvent(kind, id, detail, weapon, new Vector3(1f, 2f, 3f), Vector3.UnitZ, 2f, robot));
            Assert.AreEqual(1, output.Cues.Count, kind.ToString());
            return output.Cues[0];
        }

        [TestCase(GameEventKind.RobotHit, SoundCue.ImpactRobot)]
        [TestCase(GameEventKind.RobotDestroyed, SoundCue.RobotDestroyed)]
        [TestCase(GameEventKind.RobotAimInterrupted, SoundCue.RobotAimStopped)]
        [TestCase(GameEventKind.RobotShot, SoundCue.RobotShot)]
        public void Robot_events_play_their_own_sound_at_the_robot(GameEventKind kind, SoundCue sound)
        {
            FeedbackCue cue = Single(kind, id: 7);
            Assert.AreEqual(sound, cue.Sound);
            Assert.AreEqual(HapticPattern.None, cue.Haptic);
            Assert.IsTrue(cue.Spatial);
            Assert.AreEqual(new Vector3(1f, 2f, 3f), cue.Position);
            Assert.AreEqual(7u, cue.RobotId);
        }

        [TestCase(GameEventKind.PlayerHealed, SoundCue.Heal)]
        [TestCase(GameEventKind.PickupCollected, SoundCue.Pickup)]
        [TestCase(GameEventKind.LevelUp, SoundCue.LevelUp)]
        public void Player_events_play_a_sound_without_position(GameEventKind kind, SoundCue sound)
        {
            FeedbackCue cue = Single(kind);
            Assert.AreEqual(sound, cue.Sound);
            Assert.IsFalse(cue.Spatial);
            Assert.AreEqual(HapticPattern.None, cue.Haptic);
        }

        [Test]
        public void Damage_is_felt_strongly_and_death_as_a_double_pulse()
        {
            FeedbackCue damage = Single(GameEventKind.PlayerDamaged);
            Assert.AreEqual(SoundCue.PlayerDamaged, damage.Sound);
            Assert.AreEqual(HapticPattern.Strong, damage.Haptic);
            FeedbackCue death = Single(GameEventKind.PlayerDied);
            Assert.AreEqual(SoundCue.None, death.Sound);
            Assert.AreEqual(HapticPattern.DoublePulse, death.Haptic);
        }

        [TestCase(WeaponId.Pistol, SoundCue.PistolShot)]
        [TestCase(WeaponId.AssaultRifle, SoundCue.AssaultRifleShot)]
        [TestCase(WeaponId.SniperRifle, SoundCue.SniperRifleShot)]
        public void Each_weapon_has_its_shot_with_a_light_haptic_and_scenery_hits_add_an_impact_at_the_hit(WeaponId weapon, SoundCue sound)
        {
            var (router, output, _) = Router();
            router.Route(new FeedbackEvent(GameEventKind.PlayerShot, 0, (int)ShotHitKind.World, weapon, new Vector3(0f, 1.5f, 0f), Vector3.UnitZ, 4f));
            Assert.AreEqual(2, output.Cues.Count);
            Assert.AreEqual(sound, output.Cues[0].Sound);
            Assert.AreEqual(HapticPattern.Light, output.Cues[0].Haptic);
            Assert.AreEqual(SoundCue.ImpactScenery, output.Cues[1].Sound);
            Assert.AreEqual(new Vector3(0f, 1.5f, 4f), output.Cues[1].Position);

            // Sur un robot, l'impact vient de RobotHit ; dans le vide, aucun impact.
            router.Route(new FeedbackEvent(GameEventKind.PlayerShot, 1, (int)ShotHitKind.Robot, weapon));
            router.Route(new FeedbackEvent(GameEventKind.PlayerShot, 0, (int)ShotHitKind.None, weapon));
            Assert.AreEqual(4, output.Cues.Count);
            Assert.IsTrue(output.Cues.Skip(2).All(cue => cue.Sound == sound));
        }

        [Test]
        public void The_aim_sound_lasts_the_aim_time_of_the_robot_type()
        {
            foreach (RobotType type in new[] { RobotType.Scout, RobotType.Soldier, RobotType.Brute, RobotType.Marksman })
            {
                FeedbackCue cue = Single(GameEventKind.RobotAimStarted, 3, robot: type);
                Assert.AreEqual(SoundCue.RobotAim, cue.Sound);
                Assert.AreEqual(SimRig.Balance.Robots[type].AimTimeSeconds, cue.Seconds);
            }
        }

        [Test]
        public void Reload_plays_once_when_it_starts()
        {
            var (router, output, _) = Router();
            router.ObserveReload(false);
            router.ObserveReload(true);
            router.ObserveReload(true);
            Assert.AreEqual(1, output.Cues.Count);
            Assert.AreEqual(SoundCue.Reload, output.Cues[0].Sound);
            router.ObserveReload(false);
            router.ObserveReload(true);
            Assert.AreEqual(2, output.Cues.Count);
        }

        [Test]
        public void Settings_set_the_volume_mute_and_turn_haptics_off_and_shots_are_quieter_on_the_speaker()
        {
            var (router, output, player) = Router();
            player.Volume = 0.8f;
            router.Route(new FeedbackEvent(GameEventKind.PlayerShot, weapon: WeaponId.Pistol));
            Assert.AreEqual(0.8f * SimRig.Balance.Safety.SpeakerVolumeFactor, output.Cues[0].Volume, 1e-6f, "haut-parleur : speaker_volume_factor de balance/safety.json");
            router.Route(new FeedbackEvent(GameEventKind.RobotShot));
            Assert.AreEqual(0.8f * SimRig.Balance.Safety.SpeakerVolumeFactor, output.Cues[1].Volume, 1e-6f, "ADR 0009 : les tirs des robots aussi sont réduits sur haut-parleur");
            router.Route(new FeedbackEvent(GameEventKind.RobotDestroyed));
            Assert.AreEqual(0.8f, output.Cues[2].Volume, 1e-6f, "un autre son garde le volume du joueur");
            router.Headphones = true;
            router.Route(new FeedbackEvent(GameEventKind.PlayerShot, weapon: WeaponId.Pistol));
            Assert.AreEqual(0.8f, output.Cues[3].Volume, 1e-6f);
            router.Route(new FeedbackEvent(GameEventKind.RobotShot));
            Assert.AreEqual(0.8f, output.Cues[4].Volume, 1e-6f, "écouteurs : tous les tirs à plein volume");

            player.Haptics = false;
            router.Route(new FeedbackEvent(GameEventKind.PlayerDamaged));
            Assert.AreEqual(HapticPattern.None, output.Cues[5].Haptic);
            router.Route(new FeedbackEvent(GameEventKind.PlayerDied));
            Assert.AreEqual(6, output.Cues.Count, "ni son ni vibration : rien");

            player.Haptics = true;
            player.Volume = 0f;
            router.Route(new FeedbackEvent(GameEventKind.PlayerDamaged));
            Assert.AreEqual(SoundCue.None, output.Cues[6].Sound);
            Assert.AreEqual(HapticPattern.Strong, output.Cues[6].Haptic);
        }

        [Test]
        public void The_aim_sound_is_cut_when_the_aiming_robot_is_destroyed_and_every_aim_sound_at_a_pause_or_a_death()
        {
            var (router, output, _) = Router();
            router.Route(new FeedbackEvent(GameEventKind.RobotAimStarted, 4, robot: RobotType.Soldier));
            router.Route(new FeedbackEvent(GameEventKind.RobotAimStarted, 5, robot: RobotType.Marksman));
            router.Route(new FeedbackEvent(GameEventKind.RobotDestroyed, 4));
            CollectionAssert.AreEqual(new[] { SoundCue.RobotAim, SoundCue.RobotAim, SoundCue.RobotDestroyed, SoundCue.RobotAimStopped }, output.Cues.Select(c => c.Sound).ToArray());
            Assert.AreEqual(4u, output.Cues[3].RobotId, "seule la visée du robot détruit");

            router.Route(new FeedbackEvent(GameEventKind.RobotDestroyed, 6));
            Assert.AreEqual(5, output.Cues.Count, "robot qui ne visait pas : pas d'arrêt");

            router.ObservePause(false);
            Assert.AreEqual(5, output.Cues.Count);
            router.ObservePause(true);
            Assert.AreEqual(SoundCue.RobotAimStopped, output.Cues[5].Sound);
            Assert.AreEqual(5u, output.Cues[5].RobotId, "pause : la visée encore en cours s'arrête");
            router.ObservePause(true);
            Assert.AreEqual(6, output.Cues.Count, "une fois");

            router.Route(new FeedbackEvent(GameEventKind.RobotAimStarted, 7, robot: RobotType.Scout));
            router.Route(new FeedbackEvent(GameEventKind.RobotShot, 7));
            router.Route(new FeedbackEvent(GameEventKind.RobotAimStarted, 8, robot: RobotType.Scout));
            router.Route(new FeedbackEvent(GameEventKind.PlayerDied));
            Assert.AreEqual(SoundCue.RobotAimStopped, output.Cues.Last().Sound);
            Assert.AreEqual(8u, output.Cues.Last().RobotId, "mort : la visée en cours s'arrête ; le robot 7 a tiré, sa visée est finie");
            Assert.AreEqual(1, output.Cues.Count(c => c.Sound == SoundCue.RobotAimStopped && c.RobotId == 8));
        }

        [Test]
        public void A_real_fight_routes_the_aim_of_the_soldier_its_shots_and_the_damage()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            var rig = new SimRig(room);
            var (router, output, _) = Router();
            rig.Backend.QueueEncounter(new[] { RobotType.Soldier });
            rig.AfterStep = events =>
            {
                foreach (GameEvent e in events)
                {
                    router.Route(e, rig.Sim.Robots);
                }
            };
            Assert.IsTrue(rig.StepUntil(() => output.Cues.Any(cue => cue.Sound == SoundCue.PlayerDamaged), 40));
            FeedbackCue aim = output.Cues.First(cue => cue.Sound == SoundCue.RobotAim);
            Assert.AreEqual(SimRig.Balance.Robots[RobotType.Soldier].AimTimeSeconds, aim.Seconds);
            Assert.AreEqual(1u, aim.RobotId);
            Assert.IsTrue(output.Cues.Any(cue => cue.Sound == SoundCue.RobotShot));
        }
    }
}
