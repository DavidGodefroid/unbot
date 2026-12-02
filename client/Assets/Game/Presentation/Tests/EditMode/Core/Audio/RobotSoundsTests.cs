using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Balance;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class RobotSoundsTests
    {
        private static RobotsConfig Robots => SimRig.Balance.Robots;

        private static readonly RobotSound[] Sounds = (RobotSound[])Enum.GetValues(typeof(RobotSound));

        private static IEnumerable<TestCaseData> All()
        {
            foreach (RobotSound sound in Sounds)
            {
                foreach (RobotType type in RobotModelsTests.Types)
                {
                    if (sound != RobotSound.Step || type != RobotType.Scout)
                    {
                        yield return new TestCaseData(sound, type);
                    }
                }
            }
        }

        private static int ZeroCrossings(float[] s, int from, int to) => Enumerable.Range(from + 1, to - from - 1).Count(i => (s[i - 1] < 0f) != (s[i] < 0f));

        [TestCaseSource(nameof(All))]
        public void Each_sound_has_its_peak_never_clips_and_starts_and_ends_silently(RobotSound sound, RobotType type)
        {
            float[] s = RobotSounds.Render(sound, type, Robots);
            Assert.IsNotNull(s);
            Assert.IsTrue(s.All(float.IsFinite));
            float peak = s.Max(MathF.Abs);
            Assert.AreEqual(RobotSounds.Peak(sound), peak, 1e-5f);
            Assert.LessOrEqual(peak, 1f, "AudioClip.SetData : de −1 à 1");

            // Un écrêtage aplatit la crête : plusieurs échantillons exactement à la même valeur maximale.
            Assert.LessOrEqual(s.Count(v => MathF.Abs(v) == peak), 2, "crête aplatie");
            Assert.Less(MathF.Abs(s[0]), 1e-3f);
            Assert.Less(MathF.Abs(s[s.Length - 1]), 1e-3f);
        }

        [TestCaseSource(nameof(All))]
        public void Rendering_is_deterministic(RobotSound sound, RobotType type)
        {
            CollectionAssert.AreEqual(RobotSounds.Render(sound, type, Robots), RobotSounds.Render(sound, type, Robots));
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void Game_durations_come_from_balance(RobotType type)
        {
            Assert.AreEqual(Math.Round(Robots[type].AimTimeSeconds * SoundBuffer.SampleRate), RobotSounds.Render(RobotSound.Aim, type, Robots).Length);
            Assert.AreEqual(Math.Round(Robots.DestroyedDurationSeconds * SoundBuffer.SampleRate), RobotSounds.Render(RobotSound.Destroyed, type, Robots).Length);
            float shot = RobotSounds.Render(RobotSound.Shot, type, Robots).Length / (float)SoundBuffer.SampleRate;
            Assert.LessOrEqual(shot, 1f);
            if (Robots[type].ShotsPerBurst > 1)
            {
                Assert.LessOrEqual(shot, 1.2f * Robots.BurstIntervalSeconds, "les balles d'une rafale ne se chevauchent presque pas");
            }
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void The_aim_signal_rises_in_pitch_over_the_aim_time(RobotType type)
        {
            float[] s = RobotSounds.Render(RobotSound.Aim, type, Robots);
            int quarter = s.Length / 4;
            Assert.Greater(ZeroCrossings(s, 3 * quarter, s.Length), 1.5f * ZeroCrossings(s, 0, quarter));
        }

        [Test]
        public void Shots_hit_hard_at_once()
        {
            foreach (RobotType type in RobotModelsTests.Types)
            {
                float[] s = RobotSounds.Render(RobotSound.Shot, type, Robots);
                int loudest = Array.IndexOf(s, s.Max());
                int quietest = Array.IndexOf(s, s.Min());
                Assert.Less(Math.Min(loudest, quietest), 0.03f * SoundBuffer.SampleRate, $"{type} : attaque en moins de 30 ms");
            }
        }

        [Test]
        public void Every_sound_is_distinct_from_every_other()
        {
            var clips = All().Select(c => ((RobotSound)c.Arguments[0], (RobotType)c.Arguments[1])).Where(c => c.Item1 == RobotSound.Shot || c.Item1 == RobotSound.Step || c.Item2 == RobotType.Soldier)
                .Select(c => (Name: c.ToString(), Samples: RobotSounds.Render(c.Item1, c.Item2, Robots))).ToList();
            for (int a = 0; a < clips.Count; a++)
            {
                for (int b = a + 1; b < clips.Count; b++)
                {
                    float[] x = clips[a].Samples, y = clips[b].Samples;
                    int n = Math.Min(x.Length, y.Length);
                    double dot = 0, xx = 0, yy = 0;
                    for (int i = 0; i < n; i++)
                    {
                        dot += x[i] * y[i];
                        xx += x[i] * x[i];
                        yy += y[i] * y[i];
                    }

                    bool differ = x.Length != y.Length || Math.Abs(dot / Math.Sqrt(xx * yy)) < 0.9;
                    Assert.IsTrue(differ, $"{clips[a].Name} et {clips[b].Name}");
                }
            }

            Assert.AreEqual(4 + 3 + 5, clips.Count, "4 tirs, 3 pas, et visée, arrivée, explosion, deux impacts");
        }

        [Test]
        public void The_catalog_prepares_each_distinct_clip_once_and_type_free_sounds_are_one_clip()
        {
            IReadOnlyList<(RobotSound Sound, RobotType Type)> catalog = RobotSounds.Catalog();
            CollectionAssert.AllItemsAreUnique(catalog);
            Assert.AreEqual((4 * 2) + 3 + 4, catalog.Count, "tir et visée par type, trois pas, un atterrissage, une explosion, deux impacts");
            foreach (TestCaseData c in All())
            {
                var (sound, type) = ((RobotSound)c.Arguments[0], (RobotType)c.Arguments[1]);
                CollectionAssert.Contains(catalog, (sound, RobotSounds.ClipType(sound, type)), $"{sound} {type} préparé");
                if (!RobotSounds.DependsOnType(sound))
                {
                    CollectionAssert.AreEqual(RobotSounds.Render(sound, RobotType.Scout, Robots), RobotSounds.Render(sound, type, Robots), $"{sound} : un seul clip");
                }
            }
        }

        [TestCase("0.8", 0.8f)]
        [TestCase("0", RobotSounds.MinAimSeconds)]
        [TestCase("12.0", SoundBuffer.MaxSeconds)]
        public void An_extreme_aim_time_in_balance_is_bounded_instead_of_throwing(string aim, float seconds)
        {
            BalanceConfig balance = SimRig.LoadBalance((file, text) => file != "robots.json" ? text : text.Replace("\"aim_time_s\": 0.8,", $"\"aim_time_s\": {aim},", StringComparison.Ordinal));
            float[] s = RobotSounds.Render(RobotSound.Aim, RobotType.Brute, balance.Robots);
            Assert.AreEqual(seconds * SoundBuffer.SampleRate, s.Length, 1f);
        }

        [Test]
        public void The_flying_scout_has_no_footstep_and_bad_inputs_are_refused()
        {
            Assert.IsNull(RobotSounds.Render(RobotSound.Step, RobotType.Scout, Robots));
            Assert.Throws<ArgumentNullException>(() => RobotSounds.Render(RobotSound.Shot, RobotType.Scout, null));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SoundBuffer(0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SoundBuffer(0.1f).Finish(1.5f));
            Assert.IsTrue(new SoundBuffer(0.1f).Finish(0.5f).All(v => v == 0f), "un silence reste un silence");
        }
    }
}
