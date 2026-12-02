using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Les sons des robots branchés sur <see cref="FeedbackRouter"/>, et la réduction des
    /// tirs sur haut-parleur (section 7, ADR 0009) vérifiée pour CHAQUE tir.</summary>
    public sealed class RobotFeedbackTests
    {
        private sealed class Recorder : IFeedbackOutput
        {
            public List<FeedbackCue> Cues { get; } = new List<FeedbackCue>();

            public void Play(in FeedbackCue cue) => Cues.Add(cue);
        }

        private static (FeedbackRouter Router, Recorder Output) Router(bool headphones, Game.Core.Balance.BalanceConfig balance = null)
        {
            var output = new Recorder();
            var player = new PlayerSettings { Volume = 0.8f };
            balance ??= SimRig.Balance;
            return (new FeedbackRouter(balance.Robots, balance.Safety, player, output) { Headphones = headphones }, output);
        }

        /// <summary>Tous les tirs que le jeu peut produire : trois armes du joueur, un tir par type de robot.</summary>
        private static IEnumerable<FeedbackEvent> EveryShot()
        {
            foreach (WeaponId weapon in Enum.GetValues(typeof(WeaponId)))
            {
                yield return new FeedbackEvent(GameEventKind.PlayerShot, weapon: weapon);
            }

            foreach (RobotType type in RobotModelsTests.Types)
            {
                yield return new FeedbackEvent(GameEventKind.RobotShot, 3, position: Vector3.One, robot: type);
            }
        }

        [TestCase(null)]
        [TestCase(0.3f)]
        public void Every_shot_of_the_player_and_of_each_robot_is_quieter_on_the_speaker_and_full_with_headphones(float? factor)
        {
            // Le facteur vient de balance/safety.json, et d'aucune constante de la présentation.
            Game.Core.Balance.BalanceConfig balance = factor == null ? SimRig.Balance : SimRig.LoadBalance((file, text) => file != "safety.json" ? text
                : text.Replace("\"speaker_volume_factor\": 0.5", $"\"speaker_volume_factor\": {factor.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}", StringComparison.Ordinal));
            Assert.AreEqual(factor ?? 0.5f, balance.Safety.SpeakerVolumeFactor, 1e-6f, "le remplacement a bien eu lieu");
            float reduced = 0.8f * balance.Safety.SpeakerVolumeFactor;
            Assert.Less(reduced, 0.8f);
            int shots = 0;
            foreach (FeedbackEvent shot in EveryShot())
            {
                var (speaker, onSpeaker) = Router(false, balance);
                var (headphones, onHeadphones) = Router(true);
                speaker.Route(shot);
                headphones.Route(shot);
                Assert.IsTrue(FeedbackRouter.IsShot(onSpeaker.Cues[0].Sound), shot.Kind.ToString());
                Assert.AreEqual(reduced, onSpeaker.Cues[0].Volume, 1e-6f, $"{shot.Kind} {shot.Weapon} {shot.Robot}");
                Assert.AreEqual(0.8f, onHeadphones.Cues[0].Volume, 1e-6f);
                shots++;
            }

            Assert.AreEqual(3 + 4, shots);
        }

        [Test]
        public void A_sound_is_a_shot_exactly_when_its_name_says_so_and_nothing_else_is_reduced()
        {
            foreach (SoundCue sound in Enum.GetValues(typeof(SoundCue)))
            {
                Assert.AreEqual(sound.ToString().EndsWith("Shot", StringComparison.Ordinal), FeedbackRouter.IsShot(sound), sound.ToString());
            }

            var (router, output) = Router(false);
            router.RobotLanded(3, RobotType.Brute, Vector3.UnitY);
            router.Route(new FeedbackEvent(GameEventKind.RobotAimStarted, 3, robot: RobotType.Brute));
            router.Route(new FeedbackEvent(GameEventKind.RobotHit, 3, robot: RobotType.Brute, flag: true));
            router.RobotStep(3, RobotType.Brute, Vector3.UnitX);
            Assert.AreEqual(4, output.Cues.Count);
            Assert.IsTrue(output.Cues.All(c => c.Volume == 0.8f && c.Robot == RobotType.Brute && c.Spatial));
        }

        [Test]
        public void Robot_cues_carry_the_robot_type_and_the_weak_point_has_its_own_impact()
        {
            var (router, output) = Router(true);
            router.Route(new FeedbackEvent(GameEventKind.RobotShot, 5, robot: RobotType.Marksman));
            router.Route(new FeedbackEvent(GameEventKind.RobotHit, 5, robot: RobotType.Marksman, flag: true));
            router.Route(new FeedbackEvent(GameEventKind.RobotHit, 5, robot: RobotType.Marksman));
            router.RobotLanded(5, RobotType.Marksman, Vector3.UnitZ);
            router.Route(new FeedbackEvent(GameEventKind.RobotDestroyed, 5, detail: (int)RobotType.Marksman, robot: RobotType.Marksman));
            router.RobotStep(5, RobotType.Marksman, Vector3.UnitX);
            CollectionAssert.AreEqual(
                new[] { SoundCue.RobotShot, SoundCue.ImpactWeakPoint, SoundCue.ImpactRobot, SoundCue.RobotArrived, SoundCue.RobotDestroyed, SoundCue.RobotStep },
                output.Cues.Select(c => c.Sound));
            Assert.IsTrue(output.Cues.All(c => c.Robot == RobotType.Marksman && c.RobotId == 5u));
            Assert.AreEqual(Vector3.UnitZ, output.Cues[3].Position);
            Assert.AreEqual(Vector3.UnitX, output.Cues[5].Position);
        }

        [Test]
        public void The_end_of_the_arrival_state_is_silent_because_the_landing_sounded_at_ground_contact()
        {
            var (router, output) = Router(true);
            router.Route(new FeedbackEvent(GameEventKind.RobotArrived, 5, position: Vector3.UnitZ, robot: RobotType.Marksman));
            Assert.IsEmpty(output.Cues);
        }

        [Test]
        public void Events_from_the_simulation_resolve_the_robot_type_and_the_arrival_position()
        {
            var rig = new SimRig(Game.Core.Testing.FakeWorldGeometry.LivingRoom());
            Assert.IsTrue(rig.StepUntil(() => rig.Log.Any(e => e.Kind == GameEventKind.RobotArrived), 30));
            GameEvent arrived = rig.Log.First(e => e.Kind == GameEventKind.RobotArrived);
            var robot = rig.Robot(arrived.Id);
            FeedbackEvent resolved = FeedbackEvent.From(arrived, rig.Sim.Robots);
            Assert.AreEqual(robot.Type, resolved.Robot);
            Assert.AreEqual(robot.Position, resolved.Position);
            Assert.IsNull(FeedbackEvent.From(arrived, null).Robot);
        }

        [Test]
        public void Each_robot_cue_has_its_synthesized_sound_and_each_sound_its_cue()
        {
            var mapped = Enum.GetValues(typeof(SoundCue)).Cast<SoundCue>().Select(FeedbackRouter.RobotSoundOf).Where(s => s.HasValue).Select(s => s.Value).ToList();
            CollectionAssert.AreEquivalent(Enum.GetValues(typeof(RobotSound)), mapped);
            Assert.IsNull(FeedbackRouter.RobotSoundOf(SoundCue.PistolShot));
            Assert.IsNull(FeedbackRouter.RobotSoundOf(SoundCue.RobotAimStopped));
        }
    }
}
