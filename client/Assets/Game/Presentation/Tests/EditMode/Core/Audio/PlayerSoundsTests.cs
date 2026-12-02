using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class PlayerSoundsTests
    {
        private static IEnumerable<SoundCue> Cues() => PlayerSounds.Cues;

        [Test]
        public void Every_cue_has_exactly_one_recipe_robot_or_player_except_the_silent_ones()
        {
            foreach (SoundCue cue in (SoundCue[])Enum.GetValues(typeof(SoundCue)))
            {
                bool robot = FeedbackRouter.RobotSoundOf(cue).HasValue, player = PlayerSounds.Render(cue) != null;
                bool silent = cue == SoundCue.None || cue == SoundCue.RobotAimStopped;
                Assert.AreEqual(!silent, robot ^ player, cue.ToString());
                Assert.AreEqual(player, PlayerSounds.Cues.Contains(cue), cue.ToString());
            }
        }

        [TestCaseSource(nameof(Cues))]
        public void Each_player_sound_has_its_peak_never_clips_is_deterministic_and_fades(SoundCue cue)
        {
            float[] s = PlayerSounds.Render(cue);
            Assert.IsTrue(s.All(float.IsFinite));
            Assert.AreEqual(PlayerSounds.Peak(cue), s.Max(MathF.Abs), 1e-5f);
            Assert.AreEqual(0f, s[0]);
            Assert.AreEqual(0f, s[s.Length - 1]);
            CollectionAssert.AreEqual(s, PlayerSounds.Render(cue));
        }

        [Test]
        public void Shots_strike_at_once_and_the_sniper_rings_longest()
        {
            foreach (SoundCue shot in new[] { SoundCue.PistolShot, SoundCue.AssaultRifleShot, SoundCue.SniperRifleShot })
            {
                float[] s = PlayerSounds.Render(shot);
                int loudest = Array.IndexOf(s, s.Max());
                Assert.Less(loudest, SoundBuffer.SampleRate / 50, $"{shot} : crête dans les 20 premières ms");
                Assert.AreEqual(RobotSounds.FullPeak, PlayerSounds.Peak(shot));
            }

            Assert.Less(PlayerSounds.Render(SoundCue.AssaultRifleShot).Length, 0.15f * SoundBuffer.SampleRate, "rafale : chaque balle courte");
            Assert.Greater(PlayerSounds.Render(SoundCue.SniperRifleShot).Length, PlayerSounds.Render(SoundCue.PistolShot).Length);
            Assert.Greater(PlayerSounds.Priority(SoundCue.PlayerDamaged), RobotSounds.Priority(RobotSound.Shot), "le joueur passe avant les robots");
        }

        [Test]
        public void Every_player_sound_is_distinct_from_every_other_and_from_the_robot_shots()
        {
            var clips = PlayerSounds.Cues.Select(c => (Name: c.ToString(), Samples: PlayerSounds.Render(c))).ToList();
            foreach (Game.Core.Contracts.RobotType type in RobotModelsTests.Types)
            {
                clips.Add(("tir " + type, RobotSounds.Render(RobotSound.Shot, type, SimRig.Balance.Robots)));
            }

            for (int a = 0; a < clips.Count; a++)
            {
                for (int b = a + 1; b < clips.Count; b++)
                {
                    float[] x = clips[a].Samples, y = clips[b].Samples;
                    double dot = 0, xx = 0, yy = 0;
                    for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
                    {
                        dot += x[i] * y[i];
                        xx += x[i] * x[i];
                        yy += y[i] * y[i];
                    }

                    Assert.IsTrue(x.Length != y.Length || Math.Abs(dot / Math.Sqrt(xx * yy)) < 0.9, $"{clips[a].Name} et {clips[b].Name}");
                }
            }
        }
    }
}
