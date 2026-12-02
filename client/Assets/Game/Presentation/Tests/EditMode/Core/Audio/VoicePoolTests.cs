using System;
using System.Linq;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    public sealed class VoicePoolTests
    {
        private static int Step => RobotSounds.Priority(RobotSound.Step);

        private static int Shot => RobotSounds.Priority(RobotSound.Shot);

        [Test]
        public void A_free_voice_is_always_taken_before_any_playing_one()
        {
            var pool = new VoicePool(4);
            int[] first = Enumerable.Range(0, 4).Select(_ => pool.Acquire(0d, 1d, Step)).ToArray();
            CollectionAssert.AreEquivalent(new[] { 0, 1, 2, 3 }, first, "quatre voix libres, quatre voix différentes");

            // La voix 2 a fini plus tôt : c'est elle qu'on prend, pas la plus ancienne.
            var early = new VoicePool(3);
            early.Acquire(0d, 5d, Shot);
            early.Acquire(0d, 5d, Shot);
            early.Acquire(0d, 0.1d, Shot);
            Assert.IsTrue(early.IsFree(2, 1d));
            Assert.AreEqual(2, early.Acquire(1d, 1d, Step), "voix libre d'abord, même pour un pas");
        }

        [Test]
        public void Steps_never_cut_a_louder_sound_and_steal_only_other_steps()
        {
            var pool = new VoicePool(3);
            pool.Acquire(0d, 2d, Shot);
            pool.Acquire(0.1d, 2d, Step);
            pool.Acquire(0.2d, 2d, Shot);
            Assert.AreEqual(1, pool.Acquire(0.5d, 0.1d, Step), "un pas prend la voix d'un pas");

            var busy = new VoicePool(2);
            busy.Acquire(0d, 2d, Shot);
            busy.Acquire(0d, 2d, RobotSounds.Priority(RobotSound.Destroyed));
            Assert.AreEqual(-1, busy.Acquire(0.5d, 0.1d, Step), "toutes les voix jouent plus important : le pas se tait");
            Assert.AreEqual(-1, busy.Acquire(0.5d, 0.1d, RobotSounds.Priority(RobotSound.Impact)));
        }

        [Test]
        public void A_louder_sound_steals_the_weakest_then_the_oldest_voice()
        {
            var pool = new VoicePool(3);
            pool.Acquire(0d, 2d, Shot);
            pool.Acquire(0.1d, 2d, RobotSounds.Priority(RobotSound.Impact));
            pool.Acquire(0.2d, 2d, Step);
            Assert.AreEqual(2, pool.Acquire(0.5d, 1d, Shot), "le pas d'abord");
            Assert.AreEqual(1, pool.Acquire(0.6d, 1d, Shot), "puis l'impact");
            Assert.AreEqual(0, pool.Acquire(0.7d, 1d, Shot), "puis le plus ancien des tirs");
            Assert.Less(RobotSounds.Priority(RobotSound.Step), RobotSounds.Priority(RobotSound.Impact));
            Assert.Less(RobotSounds.Priority(RobotSound.Impact), RobotSounds.Priority(RobotSound.Destroyed));
            Assert.Throws<ArgumentOutOfRangeException>(() => new VoicePool(0));
        }
    }
}
