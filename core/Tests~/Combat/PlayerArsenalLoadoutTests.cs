using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Xunit;
using static Game.Core.Tests.Combat.CombatTestData;

namespace Game.Core.Tests.Combat
{
    /// <summary>Tableaux d'armes, changement d'arme, déblocage, prêt et dispersion (section 2 et annexe A).</summary>
    public class PlayerArsenalLoadoutTests
    {
        private static readonly WeaponsConfig Weapons = Config.Weapons;

        private static readonly WeaponInput Held = new WeaponInput(triggerHeld: true);

        private static readonly WeaponInput Tapped = new WeaponInput(triggerHeld: true, triggerPressed: true);

        // Une ligne par arme : section 2 (dégâts, cadence, mode, chargeur, portée, déblocage) et
        // annexe A (rechargement, dispersion, réserve maximale, apport d'une caisse).
        [Theory]
        [InlineData(WeaponId.Pistol, 20, 3f, false, 12, 15f, 1, 1.2f, 1f, null, null)]
        [InlineData(WeaponId.AssaultRifle, 14, 9f, true, 30, 30f, 3, 2.0f, 2f, 180, 60)]
        [InlineData(WeaponId.SniperRifle, 120, 0.7f, false, 5, 80f, 8, 2.8f, 3f, 30, 10)]
        public void Weapon_table_row(
            WeaponId id, int damage, float ratePerSecond, bool auto, int magazine, float rangeMeters, int unlockLevel,
            float reloadSeconds, float spreadDegrees, int? reserveMax, int? crateRefill)
        {
            Assert.Equal(damage, WeaponDamage.Compute(Weapons, Weapons[id], rangeMeters, weakPoint: false));
            Assert.Equal(damage * 0.5f, WeaponDamage.Compute(Weapons, Weapons[id], rangeMeters * 2f, weakPoint: false));

            // Cadence : tirs partis en 10 s à 30 Hz, bouton martelé, chargeurs agrandis pour ne pas recharger.
            int expectedShots = (int)(ratePerSecond * 10f);
            Assert.InRange(Run(Equipped(WithMagazines(1000).Weapons, id), 300, Tapped), expectedShots - 1, expectedShots + 1);

            // Mode : après le premier tir, détente tenue une seconde.
            PlayerArsenal arsenal = Equipped(Weapons, id);
            Assert.Equal(magazine, arsenal.Magazine(id));
            Assert.Equal(spreadDegrees, arsenal.SpreadDegrees);
            Assert.Equal(1, Run(arsenal, 1, Tapped));
            Assert.Equal(auto, Run(arsenal, 30, Held) > 0);

            // Caisse puis rechargement manuel : durée en pas de 30 Hz.
            arsenal.AddAmmoCrate();
            Assert.Equal(crateRefill, arsenal.Reserve(id));
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Assert.True(arsenal.IsReloading);
            int reloadTicks = 0;
            for (; reloadTicks < 600 && arsenal.IsReloading; reloadTicks++)
            {
                arsenal.Tick(TickSeconds, default);
            }

            Assert.False(arsenal.IsReloading, "rechargement toujours en cours après 20 s");
            Assert.Equal(reloadSeconds, reloadTicks * TickSeconds, 3);
            Assert.Equal(magazine, arsenal.Magazine(id));

            Run(arsenal, 5, default);
            for (int i = 0; i < 5; i++)
            {
                arsenal.AddAmmoCrate();
            }

            Assert.Equal(reserveMax, arsenal.Reserve(id));
            Assert.True(new PlayerArsenal(Weapons, unlockLevel).IsAvailable(id));
            Assert.False(new PlayerArsenal(Weapons, 1).IsAvailable(id) && unlockLevel > 1);
            Assert.Equal(unlockLevel <= 7, new PlayerArsenal(Weapons, 7).IsAvailable(id));
        }

        [Fact]
        public void Switching_takes_half_a_second_without_firing()
        {
            var arsenal = new PlayerArsenal(Weapons, 8);

            Assert.Equal(0, Run(arsenal, 1, new WeaponInput(triggerHeld: true, switchTo: WeaponId.AssaultRifle)));
            Assert.Equal(WeaponId.AssaultRifle, arsenal.Equipped);
            Assert.True(arsenal.IsSwitching);

            // 0,5 s = 15 pas : rien ne part pendant les 14 suivants, le tir reprend au quinzième.
            Assert.Equal(0, Run(arsenal, 14, Held));
            Assert.Equal(1, Run(arsenal, 1, Held));
            Assert.False(arsenal.IsSwitching);
        }

        [Fact]
        public void Switching_cancels_the_reload_in_progress()
        {
            var arsenal = new PlayerArsenal(Weapons, 8);
            Run(arsenal, 1, Tapped);
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Run(arsenal, 20, default);
            Assert.True(arsenal.IsReloading);

            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.SniperRifle));
            Assert.False(arsenal.IsReloading);

            // Retour au pistolet : le rechargement n'a pas eu lieu et ne reprend pas tout seul.
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.Pistol));
            Run(arsenal, 60, default);
            Assert.False(arsenal.IsReloading);
            Assert.Equal(11, arsenal.Magazine(WeaponId.Pistol));
        }

        [Fact]
        public void A_locked_weapon_is_refused_and_the_equipped_one_is_a_no_op()
        {
            var arsenal = new PlayerArsenal(Weapons, 2);

            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.AssaultRifle));
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.Pistol));

            Assert.Equal(WeaponId.Pistol, arsenal.Equipped);
            Assert.False(arsenal.IsSwitching);
            Assert.False(arsenal.IsAvailable(WeaponId.AssaultRifle));
            Assert.Equal(1, Run(arsenal, 1, Tapped));
        }

        [Theory]
        [InlineData(WeaponId.AssaultRifle, 60, 30, 30)] // prêtée avec 60 munitions
        [InlineData(WeaponId.SniperRifle, 10, 5, 5)] // prêtée avec 10 munitions
        public void A_loaned_weapon_is_usable_until_the_player_dies(WeaponId id, int loanAmmo, int magazine, int reserve)
        {
            var arsenal = new PlayerArsenal(Weapons, 2);
            Assert.Equal(loanAmmo, Config.Pickups.WeaponCrateLoanAmmo[id]);

            Assert.True(arsenal.LoanWeapon(id, loanAmmo));
            Assert.True(arsenal.IsAvailable(id));
            Assert.True(arsenal.IsLoaned(id));
            Assert.Equal(magazine, arsenal.Magazine(id));
            Assert.Equal(reserve, arsenal.Reserve(id));

            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: id));
            Run(arsenal, 15, default);
            Assert.Equal(1, Run(arsenal, 1, Tapped));

            arsenal.OnPlayerDeath();

            Assert.Equal(WeaponId.Pistol, arsenal.Equipped);
            Assert.False(arsenal.IsAvailable(id));
            Assert.False(arsenal.IsLoaned(id));
            Assert.Equal(0, arsenal.Magazine(id));
            Assert.Equal(0, arsenal.Reserve(id));
            Assert.Equal(1, Run(arsenal, 1, Tapped));
        }

        [Fact]
        public void Loans_top_up_and_never_replace_an_unlocked_weapon()
        {
            var arsenal = new PlayerArsenal(Weapons, 3);

            Assert.False(arsenal.LoanWeapon(WeaponId.AssaultRifle, 60));
            Assert.Equal(0, arsenal.Reserve(WeaponId.AssaultRifle));

            // Deuxième caisse du même fusil prêté : tout va en réserve, plafonnée à 30.
            arsenal.LoanWeapon(WeaponId.SniperRifle, 10);
            arsenal.LoanWeapon(WeaponId.SniperRifle, 10);
            Assert.Equal(5, arsenal.Magazine(WeaponId.SniperRifle));
            Assert.Equal(15, arsenal.Reserve(WeaponId.SniperRifle));
            arsenal.LoanWeapon(WeaponId.SniperRifle, 100);
            Assert.Equal(30, arsenal.Reserve(WeaponId.SniperRifle));

            // La mort ne retire que le prêt : l'arme équipée et débloquée reste en main.
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.AssaultRifle));
            arsenal.OnPlayerDeath();
            Assert.Equal(WeaponId.AssaultRifle, arsenal.Equipped);
            Assert.False(arsenal.IsAvailable(WeaponId.SniperRifle));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(int.MinValue)]
        public void A_loan_without_ammo_is_rejected_and_changes_nothing(int ammo)
        {
            var arsenal = new PlayerArsenal(Weapons, 2);

            Assert.Throws<ArgumentOutOfRangeException>(() => arsenal.LoanWeapon(WeaponId.AssaultRifle, ammo));
            arsenal.LoanWeapon(WeaponId.SniperRifle, 10);
            Assert.Throws<ArgumentOutOfRangeException>(() => arsenal.LoanWeapon(WeaponId.SniperRifle, ammo));

            Assert.False(arsenal.IsAvailable(WeaponId.AssaultRifle));
            Assert.Equal(0, arsenal.Magazine(WeaponId.AssaultRifle));
            Assert.Equal(5, arsenal.Magazine(WeaponId.SniperRifle));
            Assert.Equal(5, arsenal.Reserve(WeaponId.SniperRifle));
        }

        [Fact]
        public void Death_cancels_the_reload_the_switch_and_the_zoom_in_progress()
        {
            // Mort pendant un rechargement manuel : le chargeur reste à 11, rien ne reprend tout seul.
            var arsenal = new PlayerArsenal(Weapons, 8);
            Run(arsenal, 1, Tapped);
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Assert.True(arsenal.IsReloading);
            arsenal.OnPlayerDeath();
            Assert.False(arsenal.IsReloading);
            Run(arsenal, 60, default);
            Assert.False(arsenal.IsReloading);
            Assert.Equal(11, arsenal.Magazine(WeaponId.Pistol));

            // Mort pendant un changement d'arme : l'arme demandée reste en main, prête tout de suite.
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.SniperRifle));
            Assert.True(arsenal.IsSwitching);
            arsenal.OnPlayerDeath();
            Assert.False(arsenal.IsSwitching);
            Assert.Equal(WeaponId.SniperRifle, arsenal.Equipped);

            // Mort en zoom : le zoom tombe jusqu'à la prochaine demande.
            arsenal.Tick(TickSeconds, new WeaponInput(zoom: true));
            Assert.True(arsenal.IsZoomed);
            arsenal.OnPlayerDeath();
            Assert.False(arsenal.IsZoomed);
            Assert.Equal(1f, arsenal.ZoomFactor);
            Assert.Equal(3f, arsenal.SpreadDegrees);
        }

        [Fact]
        public void Death_with_an_empty_magazine_restarts_the_automatic_reload_from_zero()
        {
            var arsenal = new PlayerArsenal(Weapons, 1);
            Assert.Equal(12, RunUntil(arsenal, Tapped, () => arsenal.IsReloading));
            Run(arsenal, 30, default);

            arsenal.OnPlayerDeath();
            Assert.False(arsenal.IsReloading);

            // 1,2 s = 36 pas à compter de la reprise, pas les 6 qui restaient avant la mort.
            Run(arsenal, 1, default);
            Assert.True(arsenal.IsReloading);
            Run(arsenal, 35, default);
            Assert.True(arsenal.IsReloading);
            Run(arsenal, 1, default);
            Assert.False(arsenal.IsReloading);
            Assert.Equal(12, arsenal.Magazine(WeaponId.Pistol));
        }

        [Theory]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        [InlineData(-0.01f)]
        public void An_invalid_step_is_rejected(float dt)
        {
            var arsenal = new PlayerArsenal(Weapons, 1);

            Assert.Throws<ArgumentOutOfRangeException>(() => arsenal.Tick(dt, Tapped));
            Assert.Equal(12, arsenal.Magazine(WeaponId.Pistol));
            Assert.Equal(1, Run(arsenal, 1, Tapped));
        }

        [Fact]
        public void A_zero_step_has_no_effect()
        {
            var arsenal = new PlayerArsenal(Weapons, 8);
            var everything = new WeaponInput(
                triggerHeld: true, triggerPressed: true, reload: true, switchTo: WeaponId.SniperRifle, zoom: true);

            for (int i = 0; i < 100; i++)
            {
                Assert.False(arsenal.Tick(0f, everything));
            }

            Assert.Equal(WeaponId.Pistol, arsenal.Equipped);
            Assert.Equal(12, arsenal.Magazine(WeaponId.Pistol));
            Assert.False(arsenal.IsSwitching);
            Assert.False(arsenal.IsReloading);

            // Un rechargement en cours n'avance pas non plus.
            Run(arsenal, 1, Tapped);
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Run(arsenal, 1000, default, dt: 0f);
            Assert.True(arsenal.IsReloading);
        }

        [Fact]
        public void A_huge_step_still_fires_one_bullet_at_most()
        {
            // 9 tirs/s et des pas d'une seconde : une balle par pas, pas neuf.
            PlayerArsenal arsenal = Equipped(Weapons, WeaponId.AssaultRifle);

            Assert.Equal(5, Run(arsenal, 5, Held, dt: 1f));
            Assert.Equal(25, arsenal.Magazine(WeaponId.AssaultRifle));
        }

        [Fact]
        public void Zoom_factor_is_3_while_the_sniper_is_zoomed_and_1_otherwise()
        {
            PlayerArsenal arsenal = Equipped(Weapons, WeaponId.SniperRifle);
            Assert.Equal(1f, arsenal.ZoomFactor);

            arsenal.Tick(TickSeconds, new WeaponInput(zoom: true));
            Assert.Equal(3f, arsenal.ZoomFactor);

            arsenal.Tick(TickSeconds, default);
            Assert.Equal(1f, arsenal.ZoomFactor);

            // Pistolet et fusil d'assaut : pas de zoom, même demandé.
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.AssaultRifle));
            Run(arsenal, 15, new WeaponInput(zoom: true));
            Assert.Equal(1f, arsenal.ZoomFactor);
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.Pistol));
            Run(arsenal, 15, new WeaponInput(zoom: true));
            Assert.Equal(1f, arsenal.ZoomFactor);
            Assert.Same(Weapons, arsenal.Weapons);
        }

        [Fact]
        public void Levelling_up_unlocks_weapons_and_keeps_a_loaned_one()
        {
            var arsenal = new PlayerArsenal(Weapons, 2);
            arsenal.LoanWeapon(WeaponId.SniperRifle, 10);

            arsenal.SetPlayerLevel(3);
            Assert.True(arsenal.IsAvailable(WeaponId.AssaultRifle));
            Assert.Equal(30, arsenal.Magazine(WeaponId.AssaultRifle));
            Assert.Equal(0f, arsenal.ReserveFraction(WeaponId.AssaultRifle));
            Assert.True(arsenal.IsLoaned(WeaponId.SniperRifle));

            arsenal.SetPlayerLevel(8);
            arsenal.OnPlayerDeath();
            Assert.True(arsenal.IsAvailable(WeaponId.SniperRifle));
            Assert.False(arsenal.IsLoaned(WeaponId.SniperRifle));
            Assert.Equal(5, arsenal.Magazine(WeaponId.SniperRifle));

            arsenal.AddAmmoCrate();
            Assert.Equal(60f / 180f, arsenal.ReserveFraction(WeaponId.AssaultRifle), 4);
            Assert.Equal(1f, arsenal.ReserveFraction(WeaponId.Pistol));
        }

        [Fact]
        public void Assault_rifle_spread_grows_per_shot_up_to_the_cap_and_resets_after_the_burst()
        {
            PlayerArsenal arsenal = Equipped(Weapons, WeaponId.AssaultRifle);

            // 2° puis +0,3° par balle : la onzième balle part à 5°, les suivantes aussi.
            for (int shot = 0; shot < 14; shot++)
            {
                // 1/9 s entre deux balles : 4 pas au plus, sinon le test échoue au lieu d'attendre.
                int before = arsenal.Magazine(WeaponId.AssaultRifle);
                Assert.Equal(1, RunUntil(arsenal, Held, () => arsenal.Magazine(WeaponId.AssaultRifle) < before, maxTicks: 4));
                Assert.Equal(shot < 10 ? 2f + (0.3f * shot) : 5f, arsenal.LastShotSpreadDegrees, 3);
            }

            Assert.Equal(5f, arsenal.SpreadDegrees);

            // Détente relâchée un seul pas, avant que la cadence permette un tir : la rafale continue.
            Run(arsenal, 1, default);
            Assert.Equal(5f, arsenal.SpreadDegrees);

            // Relâchée jusqu'à un pas où l'arme pouvait tirer (1/9 s = 4 pas au plus) : retour à 2°.
            Run(arsenal, 4, default);
            Assert.Equal(2f, arsenal.SpreadDegrees);
            Run(arsenal, 1, Held);
            Assert.Equal(2f, arsenal.LastShotSpreadDegrees);
            Assert.Equal(2.3f, arsenal.SpreadDegrees, 3);

            // Un rechargement met fin à la rafale.
            arsenal.AddAmmoCrate();
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Assert.True(arsenal.IsReloading);
            Assert.Equal(2f, arsenal.SpreadDegrees);
        }

        [Fact]
        public void Sniper_spread_is_3_degrees_unzoomed_and_a_tenth_zoomed()
        {
            PlayerArsenal arsenal = Equipped(Weapons, WeaponId.SniperRifle);
            Assert.Equal(3f, arsenal.SpreadDegrees);

            arsenal.Tick(TickSeconds, new WeaponInput(triggerPressed: true, zoom: true));
            Assert.True(arsenal.IsZoomed);
            Assert.Equal(0.1f, arsenal.LastShotSpreadDegrees);

            arsenal.Tick(TickSeconds, default);
            Assert.False(arsenal.IsZoomed);
            Assert.Equal(3f, arsenal.SpreadDegrees);

            // Le pistolet n'a pas de zoom, et on ne zoome pas pendant un changement d'arme.
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.Pistol, zoom: true));
            Run(arsenal, 15, new WeaponInput(zoom: true));
            Assert.False(arsenal.IsZoomed);
            Assert.Equal(1f, arsenal.SpreadDegrees);
            arsenal.Tick(TickSeconds, new WeaponInput(switchTo: WeaponId.SniperRifle, zoom: true));
            Assert.False(arsenal.IsZoomed);
        }

        [Fact]
        public void Same_seed_gives_the_same_burst_inside_the_current_cone()
        {
            PlayerArsenal first = Equipped(Weapons, WeaponId.AssaultRifle);
            PlayerArsenal second = Equipped(Weapons, WeaponId.AssaultRifle);
            var firstRandom = new TestRandom(2026);
            var secondRandom = new TestRandom(2026);
            Vector3 aim = Vector3.Normalize(new Vector3(0.3f, -0.1f, 1f));

            for (int tick = 0; tick < 90; tick++)
            {
                bool fired = first.Tick(TickSeconds, Held);
                Assert.Equal(fired, second.Tick(TickSeconds, Held));
                if (fired)
                {
                    Vector3 direction = SpreadCone.Sample(aim, first.LastShotSpreadDegrees, firstRandom);
                    Assert.Equal(direction, SpreadCone.Sample(aim, second.LastShotSpreadDegrees, secondRandom));
                    Assert.True(SpreadConeTests.AngleDegrees(aim, direction) <= first.LastShotSpreadDegrees + 0.01f);
                }
            }
        }
    }
}
