using System;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Xunit;
using static Game.Core.Tests.Combat.CombatTestData;

namespace Game.Core.Tests.Combat
{
    /// <summary>Cadence et modes de tir (section 2, « Armes du joueur »).</summary>
    public class PlayerArsenalFireTests
    {
        private static readonly WeaponsConfig Weapons = Config.Weapons;

        private static readonly WeaponInput Held = new WeaponInput(triggerHeld: true);

        // Appui répété à chaque pas : le joueur martèle le bouton plus vite que la cadence.
        private static readonly WeaponInput Tapped = new WeaponInput(triggerHeld: true, triggerPressed: true);

        [Theory]
        [InlineData(WeaponId.Pistol, 30)] // 3 tirs/s
        [InlineData(WeaponId.AssaultRifle, 90)] // 9 tirs/s
        [InlineData(WeaponId.SniperRifle, 7)] // 0,7 tir/s
        public void Fire_rate_over_ten_seconds_at_30_Hz(WeaponId id, int expectedShots)
        {
            PlayerArsenal arsenal = Equipped(WithMagazines(1000).Weapons, id);

            Assert.InRange(Run(arsenal, 300, Tapped), expectedShots - 1, expectedShots + 1);
        }

        // Comptes exacts sur 100 s à 30 Hz (3000 pas, premier tir au pas 0) : un écart d'un dixième
        // de tir par seconde sur la cadence change le total.
        [Theory]
        [InlineData(WeaponId.Pistol, false, 300)] // 3 tirs/s, appuis répétés
        [InlineData(WeaponId.AssaultRifle, true, 900)] // 9 tirs/s, détente tenue
        [InlineData(WeaponId.SniperRifle, false, 70)] // 0,7 tir/s, appuis répétés
        public void Exact_shot_count_over_one_hundred_seconds(WeaponId id, bool held, int expectedShots)
        {
            PlayerArsenal arsenal = Equipped(WithMagazines(100000).Weapons, id);

            Assert.Equal(expectedShots, Run(arsenal, 3000, held ? Held : Tapped));
        }

        [Theory]
        [InlineData(1f / 30f)]
        [InlineData(1f / 25f)]
        [InlineData(1f / 60f)]
        [InlineData(0.0417f)]
        public void Fire_rate_does_not_drift_whatever_the_step_alignment(float dt)
        {
            // 9 tirs/s : un tir tous les 3,33 pas de 30 Hz. 90 tirs en 10 s, à un près.
            PlayerArsenal arsenal = Equipped(WithMagazines(1000).Weapons, WeaponId.AssaultRifle);

            Assert.InRange(Run(arsenal, (int)MathF.Round(10f / dt), Held, dt), 89, 91);
        }

        [Fact]
        public void Waiting_does_not_bank_extra_shots()
        {
            PlayerArsenal arsenal = Equipped(WithMagazines(1000).Weapons, WeaponId.AssaultRifle);
            Run(arsenal, 300, default);

            // 1 s : tirs à 0, 1/9, … 8/9 s, et celui de 1,0 s tombe sur le dernier pas ou juste après.
            Assert.InRange(Run(arsenal, 30, Held), 9, 10);
        }

        [Theory]
        [InlineData(WeaponId.Pistol, 1)] // semi-auto
        [InlineData(WeaponId.SniperRifle, 1)] // un tir par appui
        [InlineData(WeaponId.AssaultRifle, 18)] // auto : 9 tirs/s pendant 2 s
        public void Semi_auto_fires_once_per_press_and_auto_fires_while_held(WeaponId id, int expectedShots)
        {
            PlayerArsenal arsenal = Equipped(Weapons, id);

            int shots = Run(arsenal, 1, Tapped) + Run(arsenal, 59, Held);

            Assert.InRange(shots, expectedShots, expectedShots == 1 ? 1 : expectedShots + 1);
        }

        [Fact]
        public void Semi_auto_needs_a_press_and_ignores_presses_during_the_fire_interval()
        {
            var arsenal = new PlayerArsenal(Weapons, 1);

            Assert.Equal(0, Run(arsenal, 30, Held));
            Assert.Equal(1, Run(arsenal, 1, Tapped));
            Assert.Equal(0, Run(arsenal, 9, Tapped)); // 1/3 s = 10 pas entre deux tirs
            Assert.Equal(1, Run(arsenal, 1, Tapped));
            Assert.Equal(10, arsenal.Magazine(WeaponId.Pistol));
        }
    }
}
